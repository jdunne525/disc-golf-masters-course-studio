// InteropAudit.cs - reads a plugin dll's member references and the members an interop folder
// answers, so a release gate can say whether this build would throw MissingMethodException.
// Compiled on demand by loader\InteropAudit.ps1; it needs System.Reflection.Metadata, which
// Windows PowerShell 5.1 does not carry, so the audit runs under pwsh.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;

public static class DgmInteropAudit
{
    public static Dictionary<string, Dictionary<string, Dictionary<string, HashSet<int>>>> BuildCatalog(string dir, string[] dllNames)
    {
        var catalog = new Dictionary<string, Dictionary<string, Dictionary<string, HashSet<int>>>>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in dllNames)
        {
            var path = Path.Combine(dir, name);
            if (!File.Exists(path)) continue;
            var types = new Dictionary<string, Dictionary<string, HashSet<int>>>(StringComparer.OrdinalIgnoreCase);
            using (var stream = File.OpenRead(path))
            using (var pe = new PEReader(stream))
            {
                var md = PEReaderExtensions.GetMetadataReader(pe, MetadataReaderOptions.None);
                foreach (var h in md.TypeDefinitions)
                {
                    var t = md.GetTypeDefinition(h);
                    var full = Full(md, t.Namespace, t.Name);
                    if (!types.TryGetValue(full, out var members))
                    {
                        members = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
                        types[full] = members;
                    }
                    foreach (var mh in t.GetMethods())
                    {
                        var m = md.GetMethodDefinition(mh);
                        AddMember(members, md.GetString(m.Name), ArgCount(md.GetBlobReader(m.Signature)));
                    }
                    foreach (var fh in t.GetFields())
                    {
                        var f = md.GetFieldDefinition(fh);
                        AddMember(members, md.GetString(f.Name), -1);
                    }
                }
            }
            catalog[name] = types;
        }
        return catalog;
    }

    public static void AddMember(Dictionary<string, HashSet<int>> members, string name, int count)
    {
        if (!members.TryGetValue(name, out var counts))
        {
            counts = new HashSet<int>();
            members[name] = counts;
        }
        counts.Add(count);
    }

    // the parameter count of a signature blob: a convention byte, an optional generic-parameter
    // count, then the parameter count. A field, property or local-var signature carries none.
    public static int ArgCount(BlobReader r)
    {
        if (r.Length == 0) return -1;
        byte convention = r.ReadByte();
        if (convention == 0x06 || convention == 0x08 || convention == 0x09) return -1;
        if ((convention & 0x10) != 0) r.ReadCompressedInteger();
        return (int)r.ReadCompressedInteger();
    }

    public static string Full(MetadataReader md, StringHandle ns, StringHandle name)
    {
        var n = md.GetString(name);
        return ns.IsNil ? n : md.GetString(ns) + "." + n;
    }

    public static List<string> ReferencedMembers(string dllPath)
    {
        var results = new List<string>();
        using (var stream = File.OpenRead(dllPath))
        using (var pe = new PEReader(stream))
        {
            var md = PEReaderExtensions.GetMetadataReader(pe, MetadataReaderOptions.None);
            foreach (var h in md.MemberReferences)
            {
                var mr = md.GetMemberReference(h);
                if (mr.Parent.Kind != HandleKind.TypeReference) continue;
                var tr = md.GetTypeReference((TypeReferenceHandle)mr.Parent);
                string assembly = "";
                var scope = tr.ResolutionScope;
                if (scope.Kind == HandleKind.AssemblyReference)
                    assembly = md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)scope).Name);
                else if (scope.Kind == HandleKind.TypeReference)
                {
                    var outer = md.GetTypeReference((TypeReferenceHandle)scope);
                    if (outer.ResolutionScope.Kind == HandleKind.AssemblyReference)
                        assembly = md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)outer.ResolutionScope).Name);
                }
                int argc = ArgCount(md.GetBlobReader(mr.Signature));
                results.Add(assembly + "|" + Full(md, tr.Namespace, tr.Name) + "|" + md.GetString(mr.Name) + "|" + argc);
            }
        }
        return results;
    }
}
