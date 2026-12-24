using System.Buffers.Binary;

namespace CpuSpikeWatcher.Core.Investigation;

/// <summary>Reads what's needed from a driver file's PE header, and turns kernel-style paths into normal ones.</summary>
public static class PeImage
{
    /// <summary>The SizeOfImage field: how much memory the module takes once loaded. Null if it isn't a PE file.</summary>
    public static uint? ReadSizeOfImage(Stream stream)
    {
        Span<byte> dos = stackalloc byte[64];
        if (stream.ReadAtLeast(dos, 64, throwOnEndOfStream: false) < 64 || dos[0] != (byte)'M' || dos[1] != (byte)'Z')
        {
            return null;
        }

        var peOffset = BinaryPrimitives.ReadInt32LittleEndian(dos[0x3C..]);
        if (peOffset <= 0 || peOffset > 16 * 1024 * 1024)
        {
            return null;
        }

        // "PE\0\0" (4) + file header (20), then SizeOfImage sits 56 bytes into the optional header (PE32 and PE32+).
        Span<byte> header = stackalloc byte[24 + 60];
        stream.Seek(peOffset, SeekOrigin.Begin);
        if (stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) < header.Length
            || header[0] != (byte)'P' || header[1] != (byte)'E' || header[2] != 0 || header[3] != 0)
        {
            return null;
        }

        var size = BinaryPrimitives.ReadUInt32LittleEndian(header[(24 + 56)..]);
        return size == 0 ? null : size;
    }

    /// <summary>
    /// Turns the paths Windows gives for loaded drivers ("\SystemRoot\System32\drivers\x.sys", "\??\C:\...",
    /// "System32\drivers\x.sys", "x.sys") into full paths.
    /// </summary>
    public static string NormalizeDriverPath(string path, string windowsFolder)
    {
        var p = path.Trim();
        if (p.StartsWith(@"\??\", StringComparison.Ordinal) || p.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            return p[4..];
        }

        if (p.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase))
        {
            return windowsFolder.TrimEnd('\\') + p[@"\SystemRoot".Length..];
        }

        if (p.StartsWith(@"\Windows\", StringComparison.OrdinalIgnoreCase))
        {
            return windowsFolder.TrimEnd('\\') + p[@"\Windows".Length..];
        }

        if (p.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase))
        {
            return windowsFolder.TrimEnd('\\') + "\\" + p;
        }

        if (!p.Contains('\\'))
        {
            return windowsFolder.TrimEnd('\\') + @"\System32\drivers\" + p;
        }

        return p;
    }

    /// <summary>The file name part of a Windows path, on any OS.</summary>
    public static string FileName(string path)
    {
        var i = path.LastIndexOfAny(['\\', '/']);
        return i >= 0 ? path[(i + 1)..] : path;
    }
}
