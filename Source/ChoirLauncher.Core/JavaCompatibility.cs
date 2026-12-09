using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Reader = ChoirLauncher.Core.SongsOfSyxGameArtifactInspector.BigEndianReader;

namespace ChoirLauncher.Core;

internal static class JavaCompatibility
{
    private const int MaxClassBytes = 512 * 1024;
    private const int MaxClasses = 12_000;
    private const int MaxIssuesPerMod = 35;
    private const long MaxBytes = 64 * 1024 * 1024;

    private sealed record ClassFacts(int Major, string? BaseClass, string[] Interfaces,
        HashSet<Signature> Declarations, IReadOnlyList<string> Types, IReadOnlyList<Reference> Members);
    private readonly record struct Signature(string Name, string Descriptor, bool Field);
    private readonly record struct Reference(string Owner, Signature Member);
    private readonly record struct Constant(byte Tag, ushort First, ushort Second);

    public static IReadOnlyList<Conflict> Analyze(IReadOnlyList<ModInstallation> mods, string? gameJar,
        List<string> limitations, CancellationToken token)
    {
        if (mods.All(x => x.Jars.Count == 0)) return [];
        var findings = new List<Conflict>();
        var provided = mods.SelectMany(m => m.Jars.SelectMany(j => j.Classes))
            .Select(x => x.ClassName.Replace('.', '/')).ToHashSet(StringComparer.Ordinal);
        var vanillaFacts = new Dictionary<string, ClassFacts?>(StringComparer.Ordinal);
        var count = 0;
        var bytes = 0L;
        var incomplete = false;
        ZipArchive? vanilla = null;

        try
        {
            if (!string.IsNullOrEmpty(gameJar) && File.Exists(gameJar))
            {
                vanilla = ZipFile.OpenRead(gameJar);
                if (vanilla.Entries.Count > 500_000)
                {
                    vanilla.Dispose();
                    vanilla = null;
                    incomplete = true;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException) { incomplete = true; }

        using (vanilla)
        {
            var runtimeMajor = BundledRuntimeClassVersion(gameJar);
            foreach (var mod in mods.Where(x => x.SelectedMajorVersion is not null))
            {
                token.ThrowIfCancellationRequested();
                var issues = new HashSet<string>(StringComparer.Ordinal);
                var entries = new List<string>();
                var versionRoot = Path.Combine(mod.RootPath, $"V{mod.SelectedMajorVersion}");
                foreach (var jar in mod.Jars.Where(x => x.IsValid && x.RelativePath is not null))
                {
                    token.ThrowIfCancellationRequested();
                    if (!TryResolveJar(versionRoot, jar.RelativePath!, out var physicalPath))
                    {
                        incomplete = true;
                        continue;
                    }
                    try
                    {
                        using var archive = ZipFile.OpenRead(physicalPath);
                        if (archive.Entries.Count > ModScanner.MaxArchiveEntries) { incomplete = true; continue; }
                        var hooks = HookEvidence(archive).Take(30).ToArray();
                        if (hooks.Length > 0)
                            findings.Add(DetailedFinding.Create("java-runtime-hooks", Severity.Informational, Confidence.Proven,
                                jar.RelativePath!, [mod.InstallationId],
                                "The archive declares a recognized runtime hook or Java agent.",
                                "Check the documented target versions and runtime logs if another mod registers related hooks.",
                                hooks));
                        foreach (var entry in archive.Entries.Where(e => e.FullName.EndsWith(".class", StringComparison.Ordinal) &&
                                     !e.FullName.StartsWith("META-INF/", StringComparison.OrdinalIgnoreCase)))
                        {
                            token.ThrowIfCancellationRequested();
                            if (count >= MaxClasses || bytes >= MaxBytes) { incomplete = true; break; }
                            if (Read(entry) is not { } facts) continue;
                            if (runtimeMajor is { } supported && facts.Major > supported)
                                Add($"Class-file version {facts.Major} exceeds the bundled runtime limit of {supported}.");
                            if (vanilla is null || issues.Count >= MaxIssuesPerMod) continue;
                            foreach (var type in facts.Types.Where(t => GameNamespace(t) || FrameworkNamespace(t)))
                                if (!provided.Contains(type) && vanilla.GetEntry(type + ".class") is null)
                                    Add($"Class absent from the game JAR and enabled archives: {type}.");
                            foreach (var reference in facts.Members.Where(x => GameNamespace(x.Owner) && !provided.Contains(x.Owner)))
                            {
                                if (issues.Count >= MaxIssuesPerMod) break;
                                if (vanilla.GetEntry(reference.Owner + ".class") is not null &&
                                    FindDeclaration(reference.Owner, reference.Member) == false)
                                    Add($"Signature absent from the game class hierarchy: {reference.Owner}.{reference.Member.Name} {reference.Member.Descriptor}.");
                            }

                            void Add(string problem)
                            {
                                if (issues.Count < MaxIssuesPerMod && issues.Add(problem))
                                    entries.Add($"{jar.RelativePath}!/{entry.FullName} | {problem}");
                            }
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        incomplete = true;
                    }
                }
                if (entries.Count > 0)
                    findings.Add(DetailedFinding.Create("java-api-linkage-risk", Severity.High, Confidence.Possible,
                        mod.LogicalModId, [mod.InstallationId],
                        "Class-file signatures differ from the available game API or bundled runtime.",
                        "Check that the mod targets the selected game and Java versions. Verify that required providers are enabled and inspect launch logs for linkage errors.",
                        entries));
            }

            ClassFacts? Lookup(string name)
            {
                if (vanillaFacts.TryGetValue(name, out var result)) return result;
                var entry = vanilla?.GetEntry(name + ".class");
                result = entry is null ? null : Read(entry);
                if (vanillaFacts.Count < MaxClasses) vanillaFacts.Add(name, result);
                return result;
            }

            bool? FindDeclaration(string owner, Signature signature)
            {
                var pending = new Stack<string>();
                var seen = new HashSet<string>(StringComparer.Ordinal);
                var unresolved = false;
                pending.Push(owner);
                while (pending.TryPop(out var name))
                {
                    if (!seen.Add(name)) continue;
                    if (seen.Count > 64) return null;
                    if (provided.Contains(name)) { unresolved = true; continue; }
                    if (name == "java/lang/Object")
                    {
                        if (!signature.Field && signature.Name is "toString" or "equals" or "hashCode" or "clone" or "finalize" or
                            "getClass" or "wait" or "notify" or "notifyAll")
                            unresolved = true;
                        continue;
                    }
                    if (Lookup(name) is not { } facts) { unresolved = true; continue; }
                    if (facts.Declarations.Contains(signature)) return true;
                    if (signature.Name == "<init>") return false;
                    if (facts.BaseClass is not null) pending.Push(facts.BaseClass);
                    foreach (var item in facts.Interfaces) pending.Push(item);
                }
                return unresolved ? null : false;
            }
        }

        if (incomplete) limitations.Add("Java inspection was bounded or some class files could not be read. Some API references remain unchecked.");
        return findings;

        ClassFacts? Read(ZipArchiveEntry entry)
        {
            if (entry.Length < 10 || entry.Length > MaxClassBytes || count >= MaxClasses || bytes + entry.Length > MaxBytes)
            {
                incomplete = true;
                return null;
            }
            count++;
            bytes += entry.Length;
            try
            {
                var data = new byte[(int)entry.Length];
                using var stream = entry.Open();
                stream.ReadExactly(data);
                return Parse(data);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or OverflowException)
            {
                incomplete = true;
                return null;
            }
        }
    }

    private static ClassFacts Parse(byte[] data)
    {
        var reader = new Reader(data);
        if (reader.U4() != 0xCAFEBABE) throw new InvalidDataException();
        _ = reader.U2();
        var major = reader.U2();
        var length = reader.U2();
        var pool = new Constant[length];
        var strings = new string?[length];
        for (var i = 1; i < length; i++)
        {
            var tag = reader.U1();
            switch (tag)
            {
                case 1:
                    strings[i] = Encoding.UTF8.GetString(reader.Bytes(reader.U2()));
                    break;
                case 3 or 4:
                    reader.Skip(4);
                    break;
                case 5 or 6:
                    reader.Skip(8);
                    i++;
                    break;
                case 7 or 8 or 16 or 19 or 20:
                    pool[i] = new(tag, reader.U2(), 0);
                    break;
                case 9 or 10 or 11 or 12 or 17 or 18:
                    pool[i] = new(tag, reader.U2(), reader.U2());
                    break;
                case 15:
                    reader.Skip(3);
                    break;
                default:
                    throw new InvalidDataException();
            }
        }

        reader.Skip(4);
        var superclass = reader.U2();
        var interfaces = new string[reader.U2()];
        for (var i = 0; i < interfaces.Length; i++) interfaces[i] = ClassName(reader.U2());
        var declarations = new HashSet<Signature>();
        ReadDeclarations(ref reader, true);
        ReadDeclarations(ref reader, false);

        var types = pool.Where(x => x.Tag == 7).Select(x => Utf8(x.First)).Distinct(StringComparer.Ordinal).ToArray();
        var references = pool.Where(x => x.Tag is 9 or 10 or 11).Select(x =>
        {
            var descriptor = At(x.Second, 12);
            return new Reference(ClassName(x.First), new(Utf8(descriptor.First), Utf8(descriptor.Second), x.Tag == 9));
        }).Distinct().ToArray();
        return new(major, superclass == 0 ? null : ClassName(superclass), interfaces, declarations, types, references);

        string Utf8(int index) => index > 0 && index < strings.Length && strings[index] is { } value
            ? value : throw new InvalidDataException();
        Constant At(int index, int tag) => index > 0 && index < pool.Length && pool[index].Tag == tag
            ? pool[index] : throw new InvalidDataException();
        string ClassName(int index) => Utf8(At(index, 7).First);

        void ReadDeclarations(ref Reader source, bool fields)
        {
            var number = source.U2();
            for (var index = 0; index < number; index++)
            {
                _ = source.U2(); // Access flags.
                declarations.Add(new(Utf8(source.U2()), Utf8(source.U2()), fields));
                var attributes = source.U2();
                for (var j = 0; j < attributes; j++)
                {
                    _ = source.U2();
                    source.Skip(checked((int)source.U4()));
                }
            }
        }
    }

    private static bool GameNamespace(string type) =>
        type.StartsWith("init/", StringComparison.Ordinal) || type.StartsWith("game/", StringComparison.Ordinal) ||
        type.StartsWith("world/", StringComparison.Ordinal) || type.StartsWith("settlement/", StringComparison.Ordinal) ||
        type.StartsWith("snake2d/", StringComparison.Ordinal) || type.StartsWith("script/", StringComparison.Ordinal);

    private static bool FrameworkNamespace(string type) =>
        type.StartsWith("choir/api/", StringComparison.Ordinal) ||
        type.StartsWith("io/github/syxforge/api/", StringComparison.Ordinal) ||
        type.StartsWith("vizardalpha/polyphon/", StringComparison.Ordinal);

    private static IEnumerable<string> HookEvidence(ZipArchive archive)
    {
        foreach (var descriptor in archive.Entries.Where(e => IsHookDescriptor(e.FullName)).Take(15))
        {
            yield return descriptor.FullName;
            if (descriptor.Length is <= 0 or > 64 * 1024) continue;
            foreach (var name in ReadMixins(descriptor))
                yield return $"{descriptor.FullName} lists {name}.";
        }
        if (archive.GetEntry("META-INF/MANIFEST.MF") is { Length: > 0 and <= 65536 } manifest)
        {
            using var reader = new StreamReader(manifest.Open(), Encoding.UTF8);
            while (reader.ReadLine() is { Length: > 0 } line)
                if (line.StartsWith("Premain-Class:", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Agent-Class:", StringComparison.OrdinalIgnoreCase) ||
                    line.StartsWith("Launcher-Agent-Class:", StringComparison.OrdinalIgnoreCase))
                    yield return "META-INF/MANIFEST.MF | " + line[..Math.Min(line.Length, 180)];
        }
    }

    private static string[] ReadMixins(ZipArchiveEntry entry)
    {
        try
        {
            using var data = entry.Open();
            var buffer = new byte[(int)entry.Length];
            data.ReadExactly(buffer);
            if (data.ReadByte() != -1) return [];
            using var document = JsonDocument.Parse(buffer, new JsonDocumentOptions { MaxDepth = 24 });
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("mixins", out var values) && values.ValueKind == JsonValueKind.Array
                ? values.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String)
                    .Select(x => x.GetString()!).Where(x => x.Length is > 0 and <= 200).Take(15).ToArray() : [];
        }
        catch (JsonException) { return []; }
    }

    private static bool IsHookDescriptor(string path) =>
        path.Equals("META-INF/polyphon.json", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".mixins.json", StringComparison.OrdinalIgnoreCase) ||
        path.EndsWith(".mixin.json", StringComparison.OrdinalIgnoreCase);

    private static int? BundledRuntimeClassVersion(string? gameJar)
    {
        var root = string.IsNullOrWhiteSpace(gameJar) ? null : Path.GetDirectoryName(gameJar);
        if (root is null) return null;
        try
        {
            var file = new FileInfo(Path.Combine(root, "jre", "release"));
            if (!file.Exists || file.Length > 64 * 1024 || file.Attributes.HasFlag(FileAttributes.ReparsePoint)) return null;
            var line = File.ReadLines(file.FullName).FirstOrDefault(x => x.StartsWith("JAVA_VERSION=", StringComparison.Ordinal));
            var value = line?["JAVA_VERSION=".Length..].Trim('"').Split('.', '-');
            if (value is not { Length: > 0 }) return null;
            var version = value[0] == "1" && value.Length > 1 ? value[1] : value[0];
            return int.TryParse(version, out var major) && major is >= 6 and <= 99 ? major + 44 : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static bool TryResolveJar(string root, string relative, out string path)
    {
        path = root;
        if (Path.IsPathRooted(relative) || !Directory.Exists(root) || File.GetAttributes(root).HasFlag(FileAttributes.ReparsePoint)) return false;
        var parts = relative.Split('/', '\\');
        foreach (var part in parts)
        {
            if (part is "" or "." or "..") return false;
            path = Path.Combine(path, part);
            if ((!Directory.Exists(path) && !File.Exists(path)) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                return false;
        }
        return File.Exists(path);
    }
}
