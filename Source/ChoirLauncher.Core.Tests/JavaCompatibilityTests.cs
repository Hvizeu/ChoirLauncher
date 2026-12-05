using System.IO.Compression;
using System.Text;
using ChoirLauncher.Core;
using Xunit;

namespace ChoirLauncher.Core.Tests;

public sealed class JavaCompatibilityTests
{
    [Fact]
    public void DeepScanFindsMissingGameSignaturesAndReadsHookDeclarations()
    {
        var root = Path.Combine(Path.GetTempPath(), "choir-java-" + Guid.NewGuid().ToString("N"));
        var modRoot = Path.Combine(root, "mods", "example");
        var script = Path.Combine(modRoot, "V71", "script");
        Directory.CreateDirectory(script);
        try
        {
            var gameJar = Path.Combine(root, "SongsOfSyx.jar");
            using (var game = ZipFile.Open(gameJar, ZipArchiveMode.Create))
                Write(game, "game/Api.class", ClassFile("game/Api", null, null, null));
            using (var jar = ZipFile.Open(Path.Combine(script, "example.jar"), ZipArchiveMode.Create))
            {
                Write(jar, "mod/Example.class", ClassFile("mod/Example", "game/Api", "missingMethod", "game/Missing"));
                Write(jar, "META-INF/polyphon.json", Encoding.UTF8.GetBytes("""{"mixins":["mod.Example"]}"""));
                Write(jar, "META-INF/MANIFEST.MF", Encoding.UTF8.GetBytes("Manifest-Version: 1.0\nAgent-Class: mod.Example\n\n"));
            }
            File.WriteAllText(Path.Combine(modRoot, "_Info.txt"), "NAME: \"Example\",\nGAME_VERSION_MAJOR: 71,\n");
            var settings = Path.Combine(root, "state.txt");
            File.WriteAllText(settings, "MODS: [\n\"example\",\n],");
            var inventory = new ModScanner().Scan(new(Path.Combine(root, "mods"), Path.Combine(root, "workshop"),
                settings, gameJar, 71, "0.71.44"));
            var deep = new CompatibilityScanService().Scan(inventory, gameJar, CompatibilityScanMode.Deep);

            var risk = Assert.Single(deep.Conflicts, x => x.Category == "java-api-linkage-risk");
            Assert.Contains(risk.Evidence, x => x.Contains("game/Api.missingMethod ()V", StringComparison.Ordinal));
            Assert.Contains(risk.Evidence, x => x.Contains("game/Missing", StringComparison.Ordinal));
            Assert.False(risk.OrderResolvable);
            var hooks = Assert.Single(deep.Conflicts, x => x.Category == "java-runtime-hooks");
            Assert.Contains(hooks.Evidence, x => x.Contains("lists mod.Example", StringComparison.Ordinal));
            Assert.Contains(hooks.Evidence, x => x.Contains("Agent-Class: mod.Example", StringComparison.Ordinal));
        }
        finally { Directory.Delete(root, true); }
    }

    private static void Write(ZipArchive archive, string path, byte[] bytes)
    {
        using var stream = archive.CreateEntry(path).Open();
        stream.Write(bytes);
    }

    private static byte[] ClassFile(string name, string? referencedOwner, string? referencedMethod, string? referencedType)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(new byte[] { 0xca, 0xfe, 0xba, 0xbe });
        U2(0);
        U2(65);
        U2(referencedOwner is null ? 5 : 13);
        Utf8(name);
        Class(1);
        Utf8("java/lang/Object");
        Class(3);
        if (referencedOwner is not null)
        {
            Utf8(referencedOwner);
            Class(5);
            Utf8(referencedMethod!);
            Utf8("()V");
            writer.Write((byte)12);
            U2(7);
            U2(8);
            writer.Write((byte)10);
            U2(6);
            U2(9);
            Utf8(referencedType!);
            Class(11);
        }

        U2(0x21);
        U2(2);
        U2(4);
        U2(0); // Interfaces.
        U2(0); // Fields.
        U2(0); // Methods.
        U2(0); // Attributes.
        return stream.ToArray();

        void U2(int number)
        {
            writer.Write((byte)(number >> 8));
            writer.Write((byte)number);
        }

        void Utf8(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            writer.Write((byte)1);
            U2(bytes.Length);
            writer.Write(bytes);
        }

        void Class(int nameIndex)
        {
            writer.Write((byte)7);
            U2(nameIndex);
        }
    }
}
