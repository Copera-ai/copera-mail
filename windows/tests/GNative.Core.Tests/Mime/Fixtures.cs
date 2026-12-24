using System.Runtime.CompilerServices;
using System.Text;

namespace GNative.Core.Tests.Mime;

/// <summary>Fixture files (fictitious messages) under <c>Mime/Fixtures</c>, read next to the test sources.</summary>
internal static class Fixtures
{
    private static readonly string Directory = Path.Combine(DirectoryOf(), "Fixtures");

    public static readonly byte[] PngMagic = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    public static byte[] Data(string name) => File.ReadAllBytes(Path.Combine(Directory, name));

    public static string Text(string name) => new UTF8Encoding(false, true).GetString(Data(name));

    public static GNative.Core.Mime.MessageContent Parse(string name) => GNative.Core.Mime.MessageReader.ParseRaw(Data(name));

    public static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    public static string Lossy(byte[] bytes) => Encoding.UTF8.GetString(bytes);

    private static string DirectoryOf([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
