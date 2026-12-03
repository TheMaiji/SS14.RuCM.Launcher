using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace RuCm.Distribution;

public static class AtomicFile
{
    public static async Task WriteAsync(string path, byte[] bytes, bool overwrite, CancellationToken cancel = default)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                             FileShare.None, 4096, FileOptions.Asynchronous))
            {
                await file.WriteAsync(bytes, cancel);
                file.Flush(flushToDisk: true);
            }

            cancel.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    public static async Task<byte[]> ReadBoundedAsync(Stream stream, int limit, CancellationToken cancel)
    {
        using var result = new MemoryStream();
        var buffer = new byte[8192];
        while (true)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, limit - (int)result.Length + 1)), cancel);
            if (read == 0)
                return result.ToArray();

            if (result.Length + read > limit)
                throw new InvalidDataException("RuCM file exceeds its size limit.");

            result.Write(buffer, 0, read);
        }
    }

    public static async Task<byte[]> ReadExactAsync(Stream stream, int size, CancellationToken cancel)
    {
        var data = new byte[size];
        await stream.ReadExactlyAsync(data, cancel);
        if (await stream.ReadAsync(new byte[1], cancel) != 0)
            throw new InvalidDataException("RuCM archive is larger than expected.");

        return data;
    }
}
