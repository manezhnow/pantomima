using System.Buffers.Binary;
using System.IO.Compression;
using Pantomima.Model;
using Pantomima.Platform.MacOS;
using Pantomima.Platform.Windows;
using Pantomima.Ports;

namespace Pantomima.Platform.Tests;

public sealed class RoleTableTests
{
    [TestCase(50000, Role.Button)]
    [TestCase(50002, Role.Checkbox)]
    [TestCase(50004, Role.Textbox)]
    [TestCase(50007, Role.Listitem)]
    [TestCase(50008, Role.List)]
    [TestCase(50018, Role.Tab)]
    [TestCase(50019, Role.Tabitem)]
    [TestCase(50020, Role.Text)]
    [TestCase(50029, Role.Row)]
    [TestCase(50032, Role.Window)]
    [TestCase(50025, Role.Other)] // Custom: the fixture's ColorTile
    [TestCase(12345, Role.Other)]
    public void Uia_control_types(int controlType, Role role) => Assert.That(UiaRoles.Map(controlType), Is.EqualTo(role));

    [TestCase("AXButton", null, Role.Button)]
    [TestCase("AXCheckBox", null, Role.Checkbox)]
    [TestCase("AXTextField", null, Role.Textbox)]
    [TestCase("AXTextField", "AXSecureTextField", Role.Textbox)]
    [TestCase("AXStaticText", null, Role.Text)]
    [TestCase("AXRow", "AXTableRow", Role.Row)]
    [TestCase("AXTable", null, Role.Table)]
    [TestCase("AXTabGroup", null, Role.Tab)]
    [TestCase("AXRadioButton", "AXTabButton", Role.Tabitem)]
    [TestCase("AXRadioButton", null, Role.Other)]
    [TestCase("AXWindow", "AXStandardWindow", Role.Window)]
    [TestCase("AXPopUpButton", null, Role.Combobox)]
    [TestCase("AXSomethingNew", null, Role.Other)]
    [TestCase(null, null, Role.Other)]
    public void Ax_roles(string? role, string? subrole, Role expected) => Assert.That(AxRoles.Map(role, subrole), Is.EqualTo(expected));

    [Test]
    public void Checked_comes_from_checkboxes_and_radios_not_tabs()
    {
        Assert.That(AxRoles.HasCheckedValue("AXCheckBox", null), Is.True);
        Assert.That(AxRoles.HasCheckedValue("AXRadioButton", null), Is.True);
        Assert.That(AxRoles.HasCheckedValue("AXRadioButton", "AXTabButton"), Is.False);
        Assert.That(AxRoles.HasCheckedValue("AXButton", null), Is.False);
    }
}

public sealed class PngEncoderTests
{
    [Test]
    public void Encodes_a_valid_png_that_round_trips()
    {
        const int w = 3, h = 2;
        var rgba = Enumerable.Range(0, w * h * 4).Select(i => (byte)(i * 7)).ToArray();
        var png = PngEncoder.EncodeRgba(rgba, w, h);
        Assert.That(png.Take(8), Is.EqualTo(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }));
        Assert.That(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(16)), Is.EqualTo(w));
        Assert.That(BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(20)), Is.EqualTo(h));

        // IHDR CRC is the standard one (zlib's crc32 of "IHDR" + data).
        var ihdrCrc = BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(29));
        Assert.That(ihdrCrc, Is.EqualTo(Crc(png.AsSpan(12, 17))));

        // IDAT inflates back to filter byte 0 + the pixels of each row.
        var idatLen = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(33));
        using var z = new ZLibStream(new MemoryStream(png, 41, idatLen), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        z.CopyTo(raw);
        var expected = new List<byte>();
        for (var y = 0; y < h; y++)
        {
            expected.Add(0);
            expected.AddRange(rgba.Skip(y * w * 4).Take(w * 4));
        }
        Assert.That(raw.ToArray(), Is.EqualTo(expected.ToArray()));
        Assert.That(png[^8..^4], Is.EqualTo("IEND"u8.ToArray()));
    }

    [Test]
    public void Rejects_a_buffer_of_the_wrong_size() =>
        Assert.Throws<ArgumentException>(() => PngEncoder.EncodeRgba(new byte[5], 1, 1));

    private static uint Crc(ReadOnlySpan<byte> data)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in data)
        {
            c ^= b;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        }
        return c ^ 0xFFFFFFFFu;
    }
}
