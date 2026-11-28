# HL7 FHIR Bridge

A .NET 10 bridge that will convert HL7 v2 messages (ADT, ORM, ORU) into FHIR R4 resources using the Firely SDK (`Hl7.Fhir.R4`). `Hl7FhirBridge.Core` holds a dependency-free v2 parser and an ORU^R01 to FHIR R4 mapper (both described below). `Hl7FhirBridge.Cli` prints a message's segments and type, or with `--fhir` the mapped Bundle. `Hl7FhirBridge.Core.Tests` covers both with inline edge-case messages and the files in `samples/`. Nothing is sent to a FHIR server yet. **All data in this repository, including every patient, provider, and identifier in `samples/`, is synthetic and does not describe real people.**

## The HL7 v2 parser

I wrote my own small v2 parser instead of pulling in a library. It has no package dependencies. It handles the parts of v2 that real ORU and ORM traffic actually uses, and it's covered by focused unit tests.

### How it's organized

| File | What it does |
|---|---|
| `Hl7Delimiters.cs` | Reads the five delimiters (`\|`, `^`, `~`, `\`, `&`) from MSH-1 and MSH-2. Nothing else in the code assumes the defaults. Every class asks this one. |
| `Hl7Escape.cs` | Decodes the delimiter escapes (`\F\`, `\S\`, `\T\`, `\R\`, `\E\`) using whatever delimiters the message declared. |
| `Hl7Field.cs` | One field and the levels below it (`Hl7Field`, `Hl7Repetition`, `Hl7Component`): repetitions, components and subcomponents. |
| `Hl7Segment.cs` | One segment: its fields, plus the MSH numbering quirk (MSH-1 is the field separator itself, so every MSH field is offset by one). |
| `Hl7Message.cs` | Splits raw text into segments and exposes `AllSegments`, `Segments("OBX")` and `MessageType`. |

### What happens on a parse

1. The text is split into segments on `\r`, `\n` or `\r\n`.
2. The delimiters are read from the start of the first MSH segment.
3. Each segment is split into fields on `|`, and each field into repetitions (`~`), components (`^`) and subcomponents (`&`). All of this happens once, when the message is parsed.
4. Escape sequences are decoded last, and only on a single leaf value.

For example, `pid.GetComponent(5, 2)` on `Doe^Jane^Marie` reads the first repetition and returns its second component, `Jane`. Asking for component 9 returns `""` rather than throwing. Missing trailing fields are normal in v2, so the API never throws and never returns null for a missing value.

### Why escapes are decoded last

Take an OBX-5 of `Na\S\K ratio`. The sender escaped the `^` because it's literal text, not a separator. If the parser decoded first, that would become `Na^K ratio`, and the next split would wrongly cut it into two components. So the rule is to split on structure first, then decode the leaves. That's also why `GetField(9)` on MSH returns the raw `ORU^R01^ORU_R01`: it still has structure. To get a clean value, go down to `GetComponent`.

### Things to know when using it

- `GetComponent` and `GetSubcomponent` read the first repetition. For repeating fields such as PID-3 with several identifiers, loop over `GetRepetitions(3)`.
- Hex (`\X..\`) and formatting (`\.br\`, `\H\`) escapes are passed through unchanged for now.

## ORU^R01 to FHIR R4

`OruR01Mapper` turns a parsed ORU^R01 into a FHIR **transaction** Bundle: a Patient from PID, a DiagnosticReport for each OBR, and an Observation for each OBX. Each OBX belongs to the OBR before it. Every entry is `POST <ResourceType>` with a `urn:uuid:` fullUrl, and `subject` and `result` point at those fullUrls, so a server can resolve them inside the transaction. The mapper returns warnings alongside the Bundle instead of failing on data it can't map.

```
dotnet run --project src/Hl7FhirBridge.Cli -- --fhir samples/oru_r01_cbc_abnormal.hl7
```

The Bundle JSON goes to stdout and warnings go to stderr.

| File (`Mapping/`) | What it does |
|---|---|
| `CodeSystems.cs` | v2 coding-system abbreviations to URIs (`LN`, `SCT`, `UCUM`, `I10`). An unknown one becomes `urn:hl7v2:codesystem:<ABBR>`. |
| `V2DateTime.cs` | v2 timestamps to FHIR date, dateTime and instant, keeping the precision that was sent. A time with no offset gets the configured zone (default `America/New_York`, DST-aware). |
| `PatientMapper.cs` | PID-3 identifiers, PID-5 name, PID-7 birth date, PID-8 gender, PID-11 address, PID-13 phone. |
| `ObservationMapper.cs` | OBX: status, code, value[x] by OBX-2 (NM, ST/TX/FT, CWE/CE), reference range, interpretation, effective time (falling back to OBR-7). |
| `DiagnosticReportMapper.cs` | OBR: status, code, placer and filler identifiers, effective time and issued. |
| `OruR01Mapper.cs` | Assembles the Bundle and wires up references. Takes `MappingOptions` and an ID generator (tests pass deterministic GUIDs). |
| `FhirJson.cs` | FHIR JSON through the Firely SDK's System.Text.Json converters. |

`MappingOptions` sets the default time zone and maps assigning authorities (CX.4, EI.2) to identifier system URIs. An authority that isn't in the map becomes `urn:hl7v2:assigning-authority:<name>`.

### Choices worth knowing

- A v2 time with no seconds (`202611270900`) becomes `09:00:00`, because a FHIR dateTime with a time must include seconds. A date-only value stays a date.
- OBX-6 units default to UCUM when OBX-6.3 is empty. A named system such as `99LOCAL` is kept as `urn:hl7v2:codesystem:99LOCAL`.
- PID-8 follows the IG's `table-hl70001-to-administrative-gender` map: F, M, O and U map directly, and A (ambiguous) and N (not applicable) map to `other`. An empty PID-8 leaves gender unset. A code outside table 0001 maps to `unknown` with a warning.
- An empty OBX-3 or OBR-4 leaves `code` null with a warning. FHIR requires `code`, so the Firely validator flags the Bundle, and the tests check that it does.
