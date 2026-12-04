using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace SS14.Launcher.Utility;

internal static class SignalEffects
{
    private static readonly Lazy<byte[]> NavigationTone = new(CreateTone);
    private static int _playing;

    internal static bool SystemAllowsMotion =>
        !OperatingSystem.IsWindows() || !TryReadUiEffects(0x1042, 0, out var enabled, 0) || enabled;

    internal static void PlayNavigationTone()
    {
        if (!OperatingSystem.IsWindows() || Interlocked.CompareExchange(ref _playing, 1, 0) != 0)
            return;

        _ = Task.Run(() =>
        {
            try
            {
                PlayMemorySound(NavigationTone.Value, IntPtr.Zero, 0x0004 | 0x0002);
            }
            finally
            {
                Volatile.Write(ref _playing, 0);
            }
        });
    }

    private static byte[] CreateTone()
    {
        const int sampleRate = 16000;
        const int sampleCount = 1440;
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8);
        writer.Write(36 + sampleCount * 2);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(sampleRate);
        writer.Write(sampleRate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(sampleCount * 2);
        for (var i = 0; i < sampleCount; i++)
        {
            var gain = Math.Min(i / 48.0, 1) * Math.Exp(-4.0 * i / sampleCount);
            writer.Write((short)(820 * gain * Math.Sin(2 * Math.PI * 440 * i / sampleRate)));
        }

        return stream.ToArray();
    }

    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool TryReadUiEffects(uint action, uint param, [MarshalAs(UnmanagedType.Bool)] out bool enabled, uint flags);

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlayMemorySound(byte[] sound, IntPtr module, uint flags);
}
