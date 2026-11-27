# HL7 FHIR Bridge

A .NET 10 bridge that will convert HL7 v2 messages (ADT, ORM, ORU) into FHIR R4 resources using the Firely SDK (`Hl7.Fhir.R4`). The solution is currently scaffolding only: `Hl7FhirBridge.Core` holds a minimal HL7 v2 segment parser, `Hl7FhirBridge.Cli` prints a message's segments and type, and `Hl7FhirBridge.Core.Tests` checks parsing against the files in `samples/`. **All data in this repository, including every patient, provider, and identifier in `samples/`, is synthetic and does not describe real people.**
