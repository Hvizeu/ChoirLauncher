using System.Text;
using System.Text.Json;

namespace ChoirLauncher.Core;

internal sealed record SyxLayer(ModInstallation? Mod, string RelativePath, string Hash, SyxValue.Object? Document, string? Error)
{
    public string Owner => Mod?.InstallationId ?? "vanilla";
}

internal sealed record SyxFile(string Path, IReadOnlyList<SyxLayer> Layers, bool Layered, bool Hidden, IReadOnlyList<string> HiddenBy)
{
    public SyxEffectiveValue? Resolve(IReadOnlyDictionary<string, int>? ranks = null)
    {
        if (!Layered || Hidden || Layers.Any(x => x.Document is null)) return null;

        SyxEffectiveValue? effective = null;
        foreach (var layer in Layers.OrderBy(x => x.Mod is null ? -1 :
                     ranks?.GetValueOrDefault(x.Mod.InstallationId) ?? x.Mod.Priority ?? int.MaxValue))
        {
            var incoming = SyxEffectiveValue.From(layer.Document!, layer.Owner);
            effective = effective is null ? incoming : effective.Overlay(incoming,
                layer.Document!.Fields.ContainsKey("_JSON_ADD"),
                layer.Document.Fields.ContainsKey("_ARRAY_ADD"), "");
        }
        return effective;
    }
}

internal sealed record SyxEffectiveValue(string? Owner, SyxValue? Value, IReadOnlyDictionary<string, SyxEffectiveValue>? Fields)
{
    public static SyxEffectiveValue From(SyxValue value, string owner) => value is SyxValue.Object obj
        ? new(owner, null, obj.Fields.ToDictionary(x => x.Key, x => From(x.Value, owner), StringComparer.Ordinal))
        : new(owner, value, null);

    public SyxEffectiveValue Overlay(SyxEffectiveValue next, bool nested, bool append, string path)
    {
        if (Fields is not null && next.Fields is not null)
        {
            var fields = new Dictionary<string, SyxEffectiveValue>(Fields, StringComparer.Ordinal);
            foreach (var item in next.Fields)
                fields[item.Key] = nested && fields.TryGetValue(item.Key, out var existing)
                    ? existing.Overlay(item.Value, true, append, ChildPath(path, item.Key))
                    : item.Value;
            return new(null, null, fields);
        }
        if (Value is null || next.Value is null || Value.GetType() != next.Value.GetType() ||
            Value is SyxValue.Atom a && next.Value is SyxValue.Atom b && a.Quoted != b.Quoted)
            throw new SyxMergeException(path);

        if (append && Value is SyxValue.Array left && next.Value is SyxValue.Array right)
            return new(null, new SyxValue.Array(left.Items.Concat(right.Items).ToArray()), null);
        return next;
    }

    public SyxValue ToValue() => Value ?? new SyxValue.Object(Fields!.ToDictionary(x => x.Key, x => x.Value.ToValue(), StringComparer.Ordinal));

    public IEnumerable<(string Path, SyxEffectiveValue Node)> Leaves(string path = "")
    {
        if (Fields is null || Fields.Count == 0)
        {
            if (path.Length > 0) yield return (path, this);
            yield break;
        }

        foreach (var field in Fields.OrderBy(x => x.Key, StringComparer.Ordinal))
        {
            if (path.Length == 0 && field.Key is "_JSON_ADD" or "_ARRAY_ADD") continue;
            foreach (var item in field.Value.Leaves(ChildPath(path, field.Key)))
                yield return item;
        }
    }

    internal static string ChildPath(string path, string key) =>
        path + "/" + key.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal);
}

internal sealed class SyxMergeException(string path) : Exception("The layered values use incompatible types.")
{
    public string KeyPath { get; } = path;
}

internal static class SyxDataScope
{
    public const string ResourceDirectory = "assets/init/resource";
    public const string RoomDirectory = "assets/init/room";
    public const string TechDirectory = "assets/init/tech";

    public static string Parent(string path) => path[..path.LastIndexOf('/')];

    public static bool IsConfig(string path) => path.StartsWith("assets/init/", StringComparison.Ordinal) &&
        path.EndsWith(".txt", StringComparison.Ordinal) && path.Count(c => c == '/') >= 3;

    public static bool IsModelled(string path) => Parent(path) is ResourceDirectory or RoomDirectory or TechDirectory or "assets/init/race" ||
        path.StartsWith(ResourceDirectory + "/minable/", StringComparison.Ordinal) ||
        path.StartsWith(ResourceDirectory + "/growable/", StringComparison.Ordinal);

    public static bool IsControl(string path) => path.EndsWith("/_IgnoreVanilla.txt", StringComparison.Ordinal);

    public static string Id(string path) => path[(path.LastIndexOf('/') + 1)..^4];

    public static bool IsEnumerated(string path) => !Id(path).StartsWith('_') ||
        Parent(path) == ResourceDirectory && Id(path) is "_STONE" or "_WOOD" or "_LIVESTOCK";

    public static string Preview(SyxValue node)
    {
        var builder = new StringBuilder(256);
        Write(node, builder);
        if (builder.Length > 320) return builder.ToString(0, 320) + "...";
        return builder.ToString();

        static void Write(SyxValue value, StringBuilder result)
        {
            switch (value)
            {
                case SyxValue.Atom atom:
                    var text = atom.Value[..Math.Min(atom.Value.Length, 321)];
                    result.Append(atom.Quoted ? JsonSerializer.Serialize(text) : text);
                    break;
                case SyxValue.Object obj:
                    result.Append('{');
                    foreach (var (key, child) in obj.Fields.OrderBy(x => x.Key, StringComparer.Ordinal))
                    {
                        result.Append(key.AsSpan(0, Math.Min(key.Length, 321))).Append(": ");
                        Write(child, result);
                        if (result.Length > 320) break;
                        result.Append(", ");
                    }
                    result.Append('}');
                    break;
                case SyxValue.Array array:
                    result.Append('[');
                    foreach (var item in array.Items)
                    {
                        Write(item, result);
                        if (result.Length > 320) break;
                        result.Append(", ");
                    }
                    result.Append(']');
                    break;
            }
        }
    }
}
