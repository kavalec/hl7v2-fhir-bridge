using System.Security.Cryptography;
using System.Text;
using Hl7.Fhir.Model;

namespace Hl7FhirBridge.Core.Mapping;

/// <summary>
/// A resource ID calculated from the resource type and its business identifier: a name-based UUID
/// (RFC 4122 version 5, SHA-1). The same type, system and value always give the same ID, so a re-sent or
/// corrected message writes to the same resource with <c>PUT Type/id</c>.
/// </summary>
public static class DeterministicId
{
    /// <summary>This bridge's namespace. Changing it gives every resource a new ID, so it must stay fixed.</summary>
    public static readonly Guid Namespace = new("6f0b1c52-3a8e-4d55-9a3c-0e7f4a2b9d61");

    /// <summary>The ID for <paramref name="resourceType"/> with <paramref name="identifier"/>: <c>v5(Type|system|value)</c>.</summary>
    public static string For(string resourceType, Identifier identifier) =>
        V5(Namespace, $"{resourceType}|{identifier.System?.Trim()}|{identifier.Value?.Trim()}").ToString();

    /// <summary>An RFC 4122 version 5 UUID of <paramref name="name"/> (UTF-8) in <paramref name="namespaceId"/>.</summary>
    public static Guid V5(Guid namespaceId, string name)
    {
        // RFC 4122 hashes the namespace in network (big-endian) byte order.
        var ns = namespaceId.ToByteArray(bigEndian: true);
        var bytes = Encoding.UTF8.GetBytes(name);

        var input = new byte[ns.Length + bytes.Length];
        ns.CopyTo(input, 0);
        bytes.CopyTo(input, ns.Length);

        var hash = SHA1.HashData(input);
        var uuid = hash[..16];
        uuid[6] = (byte)((uuid[6] & 0x0F) | 0x50); // version 5
        uuid[8] = (byte)((uuid[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(uuid, bigEndian: true);
    }
}
