using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ZetPDF.Viewer.ReadAloud.Wilga;

/// <summary>Wyjście dźwięku (16 bitów, mono). Używane z jednego wątku.</summary>
internal interface IAudioSink : IDisposable
{
    /// <summary>Bloki przekazane do odtworzenia i jeszcze nieodtworzone.</summary>
    int Queued { get; }
    /// <summary>Liczba odtworzonych próbek.</summary>
    long Played { get; }
    void Write(short[] samples);
    void Pause();
    void Resume();
}

/// <summary>Wyjście bez dźwięku (testy, tryb diagnostyczny): bloki uznaje za odtworzone od razu.</summary>
internal sealed class SilentSink : IAudioSink
{
    public int Queued => 0;
    public long Played { get; private set; }
    public void Write(short[] samples) => Played += samples.Length;
    public void Pause() { }
    public void Resume() { }
    public void Dispose() { }
}

/// <summary>Domyślne urządzenie audio Windows przez waveOut (winmm).</summary>
internal sealed class WaveOutSink : IAudioSink
{
    private const int HeaderDone = 1;
    private const uint TimeSamples = 2, TimeBytes = 4;
    private static readonly int HeaderSize = Marshal.SizeOf<WaveHeader>();
    private readonly Queue<(IntPtr Header, IntPtr Data)> _blocks = new();
    private IntPtr _handle;

    public WaveOutSink(int sampleRate)
    {
        var format = new WaveFormat { Tag = 1, Channels = 1, SamplesPerSec = sampleRate, AvgBytesPerSec = sampleRate * 2, BlockAlign = 2, BitsPerSample = 16 };
        Check(waveOutOpen(out _handle, -1, ref format, IntPtr.Zero, IntPtr.Zero, 0));
    }

    public int Queued
    {
        get
        {
            while (_blocks.Count > 0 && (Marshal.PtrToStructure<WaveHeader>(_blocks.Peek().Header).Flags & HeaderDone) != 0) Release();
            return _blocks.Count;
        }
    }

    public long Played
    {
        get
        {
            var time = new MmTime { Type = TimeSamples };
            Check(waveOutGetPosition(_handle, ref time, Marshal.SizeOf<MmTime>()));
            return time.Type == TimeBytes ? time.Value / 2 : time.Value;
        }
    }

    public void Write(short[] samples)
    {
        var data = Marshal.AllocHGlobal(samples.Length * 2);
        Marshal.Copy(samples, 0, data, samples.Length);
        var header = Marshal.AllocHGlobal(HeaderSize);
        Marshal.StructureToPtr(new WaveHeader { Data = data, BufferLength = samples.Length * 2 }, header, false);
        int error = waveOutPrepareHeader(_handle, header, HeaderSize);
        if (error == 0)
        {
            error = waveOutWrite(_handle, header, HeaderSize);
            if (error != 0) waveOutUnprepareHeader(_handle, header, HeaderSize);
        }
        if (error != 0)
        {
            Marshal.FreeHGlobal(header);
            Marshal.FreeHGlobal(data);
            Check(error);
        }
        _blocks.Enqueue((header, data));
    }

    public void Pause() => Check(waveOutPause(_handle));
    public void Resume() => Check(waveOutRestart(_handle));

    private void Release()
    {
        var (header, data) = _blocks.Dequeue();
        // Gdy sterownik nadal trzyma bufor, lepiej go nie zwalniać niż uszkodzić pamięć.
        if (waveOutUnprepareHeader(_handle, header, HeaderSize) != 0) return;
        Marshal.FreeHGlobal(header);
        Marshal.FreeHGlobal(data);
    }

    public void Dispose()
    {
        if (_handle == IntPtr.Zero) return;
        waveOutReset(_handle);
        while (_blocks.Count > 0) Release();
        waveOutClose(_handle);
        _handle = IntPtr.Zero;
    }

    private static void Check(int error)
    {
        if (error != 0) throw new Win32Exception(error, $"waveOut error {error}");
    }

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat { public short Tag, Channels; public int SamplesPerSec, AvgBytesPerSec; public short BlockAlign, BitsPerSample, Extra; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WaveHeader { public IntPtr Data; public int BufferLength, BytesRecorded; public IntPtr User; public int Flags, Loops; public IntPtr Next, Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MmTime { public uint Type, Value, Rest; }

    [DllImport("winmm.dll")] private static extern int waveOutOpen(out IntPtr handle, int device, ref WaveFormat format, IntPtr callback, IntPtr instance, int flags);
    [DllImport("winmm.dll")] private static extern int waveOutPrepareHeader(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutUnprepareHeader(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutWrite(IntPtr handle, IntPtr header, int size);
    [DllImport("winmm.dll")] private static extern int waveOutPause(IntPtr handle);
    [DllImport("winmm.dll")] private static extern int waveOutRestart(IntPtr handle);
    [DllImport("winmm.dll")] private static extern int waveOutReset(IntPtr handle);
    [DllImport("winmm.dll")] private static extern int waveOutClose(IntPtr handle);
    [DllImport("winmm.dll")] private static extern int waveOutGetPosition(IntPtr handle, ref MmTime time, int size);
}
