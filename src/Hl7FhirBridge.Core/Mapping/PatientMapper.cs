using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>PID to Patient.</summary>
public static class PatientMapper
{
    public static Patient Map(Hl7Segment pid, MappingContext context)
    {
        var patient = new Patient();

        foreach (var cx in pid.GetRepetitions(3))
        {
            if (MapIdentifier(cx, context.Options) is { } identifier) patient.Identifier.Add(identifier);
        }

        foreach (var xpn in pid.GetRepetitions(5))
        {
            if (MapName(xpn) is { } name) patient.Name.Add(name);
        }

        patient.Gender = MapGender(pid.GetField(8), context);

        var birth = pid.GetField(7);
        if (birth.Length > 0)
        {
            patient.BirthDate = V2DateTime.ToFhirDate(birth);
            if (patient.BirthDate is null) context.Warn($"PID-7: could not parse birth date '{birth}'.");
        }

        foreach (var xad in pid.GetRepetitions(11))
        {
            if (MapAddress(xad) is { } address) patient.Address.Add(address);
        }

        foreach (var xtn in pid.GetRepetitions(13))
        {
            if (MapTelecom(xtn) is { } telecom) patient.Telecom.Add(telecom);
        }

        return patient;
    }

    /// <summary>CX: .1 value, .4 assigning authority (namespace ID), .5 identifier type code.</summary>
    internal static Identifier? MapIdentifier(Hl7Repetition cx, MappingOptions options)
    {
        var value = cx.GetComponent(1);
        if (value.Length == 0) return null;

        var identifier = new Identifier
        {
            Value = value,
            System = options.IdentifierSystemFor(cx.GetSubcomponent(4, 1)),
        };

        var typeCode = cx.GetComponent(5);
        if (typeCode.Length > 0)
        {
            identifier.Type = new CodeableConcept(CodeSystems.V2IdentifierType, typeCode);
        }

        return identifier;
    }

    /// <summary>XPN: .1 family, .2 given, .3 middle (as a second given name).</summary>
    private static HumanName? MapName(Hl7Repetition xpn)
    {
        var family = xpn.GetSubcomponent(1, 1); // FN.1 surname
        string[] given = [.. new[] { xpn.GetComponent(2), xpn.GetComponent(3) }.Where(g => g.Length > 0)];
        if (family.Length == 0 && given.Length == 0) return null;

        return new HumanName
        {
            Family = family.Length > 0 ? family : null,
            Given = given,
        };
    }

    /// <summary>
    /// PID-8 (HL7 table 0001), following the HL7 v2-to-FHIR ConceptMap table-hl70001-to-administrative-gender:
    /// F, M, O and U map directly, and A (ambiguous) and N (not applicable) map to other. An empty field
    /// leaves gender unset, since the sender said nothing. A code outside the table maps to unknown, with a warning.
    /// </summary>
    internal static AdministrativeGender? MapGender(string v2, MappingContext context)
    {
        switch (v2.Trim().ToUpperInvariant())
        {
            case "": return null;
            case "F": return AdministrativeGender.Female;
            case "M": return AdministrativeGender.Male;
            case "O" or "A" or "N": return AdministrativeGender.Other;
            case "U": return AdministrativeGender.Unknown;
            default:
                context.Warn($"PID-8: '{v2}' is not in HL7 table 0001. Mapped to unknown.");
                return AdministrativeGender.Unknown;
        }
    }

    /// <summary>XAD: .1 street, .2 other designation, .3 city, .4 state, .5 zip, .6 country.</summary>
    private static Address? MapAddress(Hl7Repetition xad)
    {
        string[] lines = [.. new[] { xad.GetSubcomponent(1, 1), xad.GetComponent(2) }.Where(l => l.Length > 0)];
        var address = new Address
        {
            Line = lines,
            City = NullIfEmpty(xad.GetComponent(3)),
            State = NullIfEmpty(xad.GetComponent(4)),
            PostalCode = NullIfEmpty(xad.GetComponent(5)),
            Country = NullIfEmpty(xad.GetComponent(6)),
        };

        return lines.Length > 0 || address.City is not null || address.State is not null
               || address.PostalCode is not null || address.Country is not null
            ? address
            : null;
    }

    /// <summary>
    /// PID-13 (home). XTN.1 is the number as sent. When it is empty, the number is built from .6 area code
    /// and .7 local number. An Internet entry (.2 NET or .3 Internet) becomes an email from .4.
    /// </summary>
    private static ContactPoint? MapTelecom(Hl7Repetition xtn)
    {
        if (xtn.GetComponent(2) == "NET" || xtn.GetComponent(3).Equals("Internet", StringComparison.OrdinalIgnoreCase))
        {
            var email = xtn.GetComponent(4);
            return email.Length > 0
                ? new ContactPoint(ContactPoint.ContactPointSystem.Email, ContactPoint.ContactPointUse.Home, email)
                : null;
        }

        var number = xtn.GetComponent(1);
        if (number.Length == 0)
        {
            var area = xtn.GetComponent(6);
            var local = xtn.GetComponent(7);
            number = local.Length == 0 ? string.Empty : area.Length > 0 ? $"({area}){local}" : local;
        }

        return number.Length > 0
            ? new ContactPoint(ContactPoint.ContactPointSystem.Phone, ContactPoint.ContactPointUse.Home, number)
            : null;
    }

    private static string? NullIfEmpty(string s) => s.Length > 0 ? s : null;
}
