using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;

class ProbeApp
{
    static MetadataLoadContext _mlc;

    static void Main(string[] args)
    {
        var paths = new List<string>();
        paths.AddRange(Directory.GetFiles(RuntimeEnvironment.GetRuntimeDirectory(), "*.dll"));
        foreach (var shared in new[] { "/usr/share/dotnet/shared/Microsoft.AspNetCore.App", "/usr/share/dotnet/shared/Microsoft.NETCore.App" })
        {
            if (Directory.Exists(shared))
            {
                foreach (var dir in Directory.GetDirectories(shared)) paths.AddRange(Directory.GetFiles(dir, "*.dll"));
            }
        }

        var pkgRoot = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? "/root/.nuget/packages";
        if (Directory.Exists(pkgRoot))
        {
            foreach (var dll in Directory.GetFiles(pkgRoot, "*.dll", SearchOption.AllDirectories))
            {
                if (dll.Contains("/lib/") || dll.Contains("/ref/")) paths.Add(dll);
            }
        }

        var unique = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in paths.OrderByDescending(p => p.Contains("/net10.0/") || p.Contains("/net9.0/")))
        {
            if (seen.Add(Path.GetFileName(p))) unique.Add(p);
        }

        _mlc = new MetadataLoadContext(new PathAssemblyResolver(unique));

        // "~~Needle" lists every public type whose name contains Needle, which is how you find the
        // type you are looking for when you do not know what it is called.
        foreach (var w in args.Where(a => a.StartsWith("~~", StringComparison.Ordinal)))
        {
            foreach (var dll in new[] { "MediaBrowser.Controller.dll", "MediaBrowser.Model.dll", "MediaBrowser.Common.dll" })
            {
                var path = FindDll(dll);
                if (path == null) continue;
                try
                {
                    var asm = _mlc.LoadFromAssemblyPath(path);
                    foreach (var t in asm.GetTypes().Where(t => t != null && t.IsPublic && t.Name.Contains(w.Substring(2))))
                        Console.WriteLine($"{dll}  {t.FullName}");
                }
                catch (ReflectionTypeLoadException e)
                {
                    foreach (var t in e.Types.Where(t => t != null && t.IsPublic && t.Name.Contains(w.Substring(2))))
                        Console.WriteLine($"{dll}  {t.FullName}");
                }
            }
        }

        var wanted = args.Where(a => !a.StartsWith("~~", StringComparison.Ordinal)).ToArray();
        if (wanted.Length == 0)
        {
            wanted = new[] { "IUserManager", "Policies", "ILibraryManager", "InternalItemsQuery", "IScheduledTask", "PluginPageInfo", "IApplicationPaths", "User", "RequiresElevationAttribute", "ImageType", "Episode", "IPlugin" };
        }

        foreach (var w in wanted) Dump(w);
    }

    static void Dump(string typeName)
    {
        foreach (var dll in new[] { "MediaBrowser.Controller.dll", "MediaBrowser.Model.dll", "MediaBrowser.Common.dll", "Jellyfin.Database.Implementations.dll" })
        {
            var path = FindDll(dll);
            if (path == null) continue;
            Assembly asm;
            try { asm = _mlc.LoadFromAssemblyPath(path); } catch { continue; }
            Type[] types;
            try { types = asm.GetTypes(); }
            catch (ReflectionTypeLoadException e) { types = e.Types.Where(t => t != null).ToArray(); }

            foreach (var t in types.Where(t => t != null && t.Name == typeName && (t.IsPublic || t.IsNestedPublic)))
            {
                Console.WriteLine($"### {t.FullName}  [{dll}] {(t.IsInterface ? "interface" : t.IsEnum ? "enum" : "class")}");
                foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly))
                    Console.WriteLine($"  fld {f.FieldType.Name,-34} {f.Name} = {f.GetRawConstantValue()}");

                foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    var pt = p.PropertyType.IsArray ? p.PropertyType.GetElementType().Name + "[]" : p.PropertyType.Name;
                    Console.WriteLine($"  prop {pt,-34} {p.Name} {(p.CanWrite ? "{get;set;}" : "{get;}")}");
                }

                foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Where(m => !m.IsSpecialName))
                {
                    var ps = string.Join(", ", m.GetParameters().Select(a => (a.ParameterType.IsArray ? a.ParameterType.GetElementType().Name + "[]" : a.ParameterType.Name) + " " + a.Name));
                    var ret = m.ReturnType.IsArray ? m.ReturnType.GetElementType().Name + "[]" : m.ReturnType.Name;
                    Console.WriteLine($"  meth {ret,-34} {m.Name}({ps})");
                }
            }
        }
    }

    static string FindDll(string dll)
    {
        var pkgRoot = Environment.GetEnvironmentVariable("NUGET_PACKAGES") ?? "/root/.nuget/packages";
        foreach (var name in new[] { "jellyfin.controller", "jellyfin.model", "jellyfin.common", "jellyfin.database.implementations" })
        {
            foreach (var tfm in new[] { "net10.0", "net9.0", "net8.0" })
            {
                var p = Path.Combine(pkgRoot, name, "12.4.0", "lib", tfm, dll);
                if (File.Exists(p)) return p;
            }
        }
        return null;
    }
}
