using System.Text;
using System.Text.Json;

namespace ChoirLauncher.Core;

internal abstract record SyxValue
{
    public abstract string Display();

    internal sealed record Atom(string Value, bool Quoted) : SyxValue
    {
        public override string Display() => Quoted ? JsonSerializer.Serialize(Value) : Value;
    }

    internal sealed record Object(IReadOnlyDictionary<string, SyxValue> Fields) : SyxValue
    {
        public SyxValue? Get(string key) => Fields.GetValueOrDefault(key);
        public override string Display() => "{" + string.Join(", ", Fields.Select(x => $"{JsonSerializer.Serialize(x.Key)}: {x.Value.Display()}")) + "}";
    }

    internal sealed record Array(IReadOnlyList<SyxValue> Items) : SyxValue
    {
        public override string Display() => "[" + string.Join(", ", Items.Select(x => x.Display())) + "]";
    }
}

internal sealed class SyxConfigParser(string source)
{
    private const int MaxDepth = 48;
    private const int MaxNodes = 30_000;
    private int position;
    private int nodes;

    public SyxValue.Object Parse() => ReadObject(0, false);

    private SyxValue.Object ReadObject(int depth, bool nested)
    {
        var fields = new Dictionary<string, SyxValue>(StringComparer.Ordinal);
        while (true)
        {
            SkipTrivia();
            if (nested && Take('}')) break;
            if (!nested && position == source.Length) break;

            var start = position;
            while (position < source.Length && source[position] is not (':' or ',' or '{' or '}' or '[' or ']' or '\r' or '\n' or '"'))
                position++;
            if (!Take(':')) throw Error("Expected an unquoted key followed by a colon.");
            var key = source[start..(position - 1)].Trim();
            if (key.Length is 0 or > 512) throw Error("Expected a key of at most 512 characters.");
            var value = ReadValue(depth + 1);
            if (!fields.TryAdd(key, value)) throw Error("Duplicate key.");
            RequireComma();
        }
        return new(fields);
    }

    private SyxValue ReadValue(int depth)
    {
        if (depth > MaxDepth || ++nodes > MaxNodes) throw Error("Configuration structure exceeds the analysis limit.");
        SkipTrivia();
        if (Take('{')) return ReadObject(depth, true);
        if (Take('['))
        {
            var items = new List<SyxValue>();
            SkipTrivia();
            while (!Take(']'))
            {
                items.Add(ReadValue(depth + 1));
                RequireComma();
                SkipTrivia();
            }
            return new SyxValue.Array(items);
        }
        if (Take('"'))
        {
            var start = position;
            // The game treats a quote followed by a comma as the delimiter. Preserve the payload.
            while (position + 1 < source.Length && !(source[position] == '"' && source[position + 1] == ','))
                position++;
            if (position + 1 >= source.Length) throw Error("Expected a closing quote followed by a comma.");
            return new SyxValue.Atom(source[start..position++], true);
        }

        var beginning = position;
        while (position < source.Length && source[position] is not (',' or '{' or '}' or '[' or ']' or '\r' or '\n'))
            position++;
        var atom = source[beginning..position].Trim();
        if (atom.Length == 0) throw Error("Expected a value.");
        return new SyxValue.Atom(atom, false);
    }

    private void RequireComma()
    {
        SkipTrivia();
        if (!Take(',')) throw Error("Expected a trailing comma.");
    }

    private bool Take(char value)
    {
        if (position >= source.Length || source[position] != value) return false;
        position++;
        return true;
    }

    private void SkipTrivia()
    {
        while (position < source.Length)
        {
            if (char.IsWhiteSpace(source[position]) || (position == 0 && source[position] == '\uFEFF'))
                position++;
            else if (source.AsSpan(position).StartsWith("**", StringComparison.Ordinal))
                while (position < source.Length && source[position] is not ('\r' or '\n')) position++;
            else
                break;
        }
    }

    private FormatException Error(string explanation) =>
        new($"{explanation} Character {position + 1}.");
}
