# HL7 FHIR Bridge

A .NET 10 bridge that will convert HL7 v2 messages (ADT, ORM, ORU) into FHIR R4 resources using the Firely SDK (`Hl7.Fhir.R4`). `Hl7FhirBridge.Core` holds a dependency-free v2 parser, mappers for ORU^R01 (results) and ORM^O01 (orders), and a small FHIR server client (all described below). `Hl7FhirBridge.Cli` converts a message to a FHIR transaction Bundle, validates it on a server, or posts it. `Hl7FhirBridge.Core.Tests` covers all of it with inline edge-case messages and the files in `samples/`, plus one opt-in test against a live server. **All data in this repository, including every patient, provider, and identifier in `samples/`, is synthetic and does not describe real people.**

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

## v2 to FHIR R4

`MessageTypes.Map` reads MSH-9 and picks the mapper. Each one returns a FHIR **transaction** Bundle and a list of warnings. It warns rather than failing on data it can't map.

| Message | Bundle |
|---|---|
| ORU^R01 | Patient (PID), the ordering Practitioner (OBR-16), a DiagnosticReport per OBR, an Observation per OBX. Each OBX belongs to the OBR before it. |
| ORM^O01 | Patient (PID), and for each ORC + OBR the requesting Practitioner (ORC-12, falling back to OBR-16) and a ServiceRequest. |

Every entry has a `urn:uuid:` fullUrl, and how it is written depends on its type (see below).

### Write strategy and corrections

Every write is keyed on an identifier, so posting the same message twice creates nothing new. What happens to an existing resource depends on who owns the data:

| Resource | Request | Keyed on | On a re-post |
|---|---|---|---|
| Patient | `POST Patient` + `ifNoneExist` | its first PID-3 identifier | left unchanged (`200 existing`) |
| Practitioner | `POST Practitioner` + `ifNoneExist` | its NPI (`http://hl7.org/fhir/sid/us-npi`) when XCN.9 or XCN.13 is `NPI`, otherwise XCN.1 with the XCN.9 authority | left unchanged |
| ServiceRequest | `PUT ServiceRequest/<id>` | placer order number | replaced (`200 updated`) |
| DiagnosticReport | `PUT DiagnosticReport/<id>` | filler order number | replaced |
| Observation | `PUT Observation/<id>` | `<filler number>-<OBX-3 code>`, plus `-<OBX-4>` when there is a sub-ID, under the filler system | replaced |

- **Patient and Practitioner are created once and never overwritten.** The lab isn't the source of truth for demographics. `ifNoneExist` is `identifier=<system>|<value>`, with FHIR search characters (`\ | , $`) backslash-escaped and then percent-encoded. If more than one resource on the server already matches, the server answers `412` and the CLI says `more than one <Type> matches identifier <system>|<value>`.
- **Orders and results are overwritten by the latest message.** A corrected ORU (OBR-25 `C`, OBX-11 `C`) replaces the original DiagnosticReport and Observations in place. The server keeps the old content as earlier versions, so the hemoglobin Observation goes from version 1 (`final`, 10.9) to version 2 (`corrected`, 11.4) with the same server ID.
- **IDs are calculated, not assigned by the server.** `<id>` is a version 5 UUID of `Type|system|value` (`Mapping/DeterministicId.cs`), so every message about the same order or result writes to the same resource. Resources written this way are linked by `Type/<id>`. Patient and Practitioner, being POSTs, are linked by their `urn:uuid:` fullUrl, which the server swaps for the real ID.

**Why not `PUT Observation?identifier=...` (conditional update)?** That was the first design. Firely Server doesn't swap `urn:uuid` links that point at conditional-update entries, so a DiagnosticReport's `result` was saved with dead `urn:uuid:` links. Reordering entries doesn't help, and Firely rejects conditional references (`Observation?identifier=...` used as a link) with a 412. Calculated IDs avoid the problem on any server, because there's nothing left to resolve. The catch is that the server must accept client-chosen IDs: Firely and HAPI do, and some production servers don't.

**Assumption: a corrected ORU re-sends every OBX of the order**, as HL7 v2 expects, not just the changed ones. Each post replaces the DiagnosticReport, so its `result` list is whatever the latest message contains. An OBX left out of a correction is dropped from the report's `result`, but its Observation isn't deleted and keeps its last value.

A resource with no identifier that has both a system and a value is sent as a plain `POST`, with a warning, because a new copy is created on every post. The same Practitioner ordering several tests is added only once.

### Orders and placer/filler identifiers

`DiagnosticReport.basedOn` is a **logical reference** to the order: `identifier` (the placer number) and `type: ServiceRequest`, with no `reference` string. It stays valid whether or not the ServiceRequest is on the server.

Placer and filler identifiers use OBR/ORC `EI.2` (namespace) through the assigning-authority map when it's present. Otherwise the system is `urn:hl7v2:placer:<facility>` or `urn:hl7v2:filler:<facility>`. The facility depends on which way the message goes, so that an order and its results get the **same** placer system:

| Message | Placer facility | Filler facility |
|---|---|---|
| ORM (hospital to lab) | MSH-4 (sending) | MSH-6 (receiving) |
| ORU (lab to hospital) | MSH-6 (receiving) | MSH-4 (sending) |

ServiceRequest also maps ORC-1 to `status` (NW active, CA or DC revoked, HD on-hold, otherwise unknown), `intent` (always `order`), OBR-27.6 to `priority` (R routine, S stat, A asap) and ORC-9 to `authoredOn`.

### Files

| File (`Mapping/`) | What it does |
|---|---|
| `CodeSystems.cs` | v2 coding-system abbreviations to URIs (`LN`, `SCT`, `UCUM`, `I10`). An unknown one becomes `urn:hl7v2:codesystem:<ABBR>`. |
| `V2DateTime.cs` | v2 timestamps to FHIR date, dateTime and instant, keeping the precision that was sent. A time with no offset gets the configured zone (default `America/New_York`, DST-aware). |
| `PatientMapper.cs` | PID-3 identifiers, PID-5 name, PID-7 birth date, PID-8 gender, PID-11 address, PID-13 phone. |
| `PractitionerMapper.cs` | XCN to Practitioner: name, and the ID as an NPI or with its assigning authority. |
| `ObservationMapper.cs` | OBX: status, code, value[x] by OBX-2 (NM, ST/TX/FT, CWE/CE), reference range, interpretation, effective time (falling back to OBR-7), and the result identifier. |
| `DiagnosticReportMapper.cs` | OBR: status, code, placer and filler identifiers, `basedOn`, effective time and issued. |
| `ServiceRequestMapper.cs` | ORC + OBR: status, intent, code, priority, authoredOn, placer and filler identifiers, ordering provider. |
| `OrderIdentifiers.cs` | Placer and filler identifier rules, and which MSH field is which facility. |
| `IdentifierQuery.cs` | Builds the `identifier=<system>\|<value>` query used by `ifNoneExist`. |
| `DeterministicId.cs` | Calculates a resource ID (UUID v5) from its type and identifier. |
| `TransactionBuilder.cs` | Holds the write strategy per resource type, adds entries, and handles duplicate identifiers. |
| `OruR01Mapper.cs`, `OrmO01Mapper.cs` | Assemble each Bundle. Each takes `MappingOptions` and an ID generator (tests pass deterministic GUIDs). |
| `MessageTypes.cs` | Picks the mapper from MSH-9. |
| `FhirJson.cs` | FHIR JSON through the Firely SDK's System.Text.Json converters. |

`MappingOptions` sets the default time zone and maps assigning authorities (CX.4, EI.2, XCN.9) to identifier system URIs. An authority that isn't in the map becomes `urn:hl7v2:assigning-authority:<name>`.

### Choices worth knowing

- A v2 time with no seconds (`202611270900`) becomes `09:00:00`, because a FHIR dateTime with a time must include seconds. A date-only value stays a date.
- OBX-6 units default to UCUM when OBX-6.3 is empty. A named system such as `99LOCAL` is kept as `urn:hl7v2:codesystem:99LOCAL`.
- PID-8 follows the IG's `table-hl70001-to-administrative-gender` map: F, M, O and U map directly, and A (ambiguous) and N (not applicable) map to `other`. An empty PID-8 leaves gender unset. A code outside table 0001 maps to `unknown` with a warning.
- An empty OBX-3 or OBR-4 leaves `code` null with a warning. FHIR requires `code`, so the Firely validator flags the Bundle, and the tests check that it does.

## Using a FHIR server

```
dotnet run --project src/Hl7FhirBridge.Cli -- convert  samples/oru_r01_cbc_abnormal.hl7   # print the Bundle
dotnet run --project src/Hl7FhirBridge.Cli -- validate samples/oru_r01_cbc_abnormal.hl7   # Bundle/$validate
dotnet run --project src/Hl7FhirBridge.Cli -- post     samples/oru_r01_cbc_abnormal.hl7   # post as a transaction
dotnet run --project src/Hl7FhirBridge.Cli -- segments samples/oru_r01_cbc_abnormal.hl7   # segment list only
```

Mapping warnings and the server URL go to stderr, so stdout stays clean JSON or a clean table. `post` prints one row per entry: resource type, method, status (`201 created`, `200 updated` for a PUT, or `200 existing` for a POST that matched), version and server ID as `Type/id`. The version is whatever the server puts after `_history/` (or in the ETag). HAPI counts 1, 2, 3 and Firely uses GUIDs. Absolute locations (Firely) and relative ones (HAPI) both reduce to `Type/id`. If the server rejects the request, its OperationOutcome issues are printed one per line. `validate` exits with 2 when the server reports errors.

The server URL is chosen in this order:

1. `--server <url>`
2. the `FHIR_SERVER_URL` environment variable
3. `FhirServer:BaseUrl` in `src/Hl7FhirBridge.Cli/appsettings.json`
4. `https://server.fire.ly/r4`

The client (`Server/FhirServerClient.cs`) uses `HttpClient` with `application/fhir+json` rather than Firely's `FhirClient`. That keeps it testable with a stub handler, and it reads an OperationOutcome from any status code, which matters when a server answers a transaction with HTTP 500.

> **Public HAPI (`hapi.fhir.org/baseR4`) currently rejects our ORU Bundles** with HTTP 500. HAPI builds a narrative for each DiagnosticReport, and its template evaluates `result.resource.interpretation.coding[0].display`. That fails because `interpretation` repeats in R4, so it only goes wrong when the interpretation has a display, as ours does. The Bundle is valid: HAPI's own `Bundle/$validate` reports no errors. Use Firely's server, or another one, until HAPI fixes the template.

Public test servers are open to everyone and get reset from time to time. Post only synthetic data.

### Live integration test

Two tests talk to a live server. One posts the CBC ORU twice and checks that the second post creates nothing. The other posts the abnormal ORU and then the corrected one, and checks that the hemoglobin Observation keeps its server ID, now has two versions, and reads back as `corrected` with 11.4, and that the DiagnosticReport is `corrected` and still links to the same three Observations. Each run gives the MRN, filler number and NPI a unique suffix, so leftovers on a public server can't match and can't cause a 412. Both are skipped unless `FHIR_INTEGRATION=1`, so CI never depends on a public server:

```
FHIR_INTEGRATION=1 dotnet test --filter Category=Integration
```
