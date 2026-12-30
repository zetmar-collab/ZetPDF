using System.Runtime.InteropServices;

namespace ZetPDF.Viewer.ReadAloud.Export;

/// <summary>
/// Koder MP3 wbudowany w Windows (Media Foundation), więc program nie dołącza własnego. Edycje „N” bez pakietu Media Feature Pack go nie mają.
/// Koder przyjmuje 32, 44,1 i 48 kHz; <see cref="RateFor"/> podaje, do czego podnieść próbkowanie głosu.
/// </summary>
internal static class Mp3Encoder
{
    private static readonly Guid Audio = new("73647561-0000-0010-8000-00AA00389B71");
    private static readonly Guid Pcm = new("00000001-0000-0010-8000-00AA00389B71");
    private static readonly Guid Mp3 = new("00000055-0000-0010-8000-00AA00389B71");
    private static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    private static readonly Guid SubType = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    private static readonly Guid Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    private static readonly Guid SamplesPerSecond = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    private static readonly Guid BytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    private static readonly Guid BlockAlignment = new("322de230-9eeb-43bd-ab7a-ff412251541d");
    private static readonly Guid BitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    private const int Version = 0x00020070, StartupLite = 1;

    /// <summary>Częstotliwość MP3 będąca całkowitą wielokrotnością częstotliwości głosu.</summary>
    public static int RateFor(int source) =>
        new[] { 44100, 48000, 32000 }.FirstOrDefault(r => r % source == 0) is var r and > 0 ? r : throw new NotSupportedException("Sample rate " + source);

    public static bool IsAvailable()
    {
        try
        {
            Check(MFStartup(Version, StartupLite));
            try { return OutputType(44100, 64000) is not null; }
            finally { MFShutdown(); }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException) { return false; }
    }

    /// <summary>Koduje 16-bitowe mono z <paramref name="pcm"/> (do końca strumienia) do pliku MP3.</summary>
    public static void Encode(Stream pcm, int sourceRate, string path, int bitrate, CancellationToken ct)
    {
        int rate = RateFor(sourceRate);
        var resampler = new Upsampler(rate / sourceRate);
        Check(MFStartup(Version, StartupLite));
        IMFSinkWriter? writer = null;
        try
        {
            var output = OutputType(rate, bitrate) ?? throw new COMException("MP3 encoder not available", unchecked((int)0xC00D5212));
            Check(MFCreateSinkWriterFromURL(path, IntPtr.Zero, IntPtr.Zero, out writer));
            writer.AddStream(output, out int stream);
            Check(MFCreateMediaType(out var input));
            Set(input, MajorType, Audio);
            Set(input, SubType, Pcm);
            Set(input, Channels, 1);
            Set(input, SamplesPerSecond, rate);
            Set(input, BitsPerSample, 16);
            Set(input, BlockAlignment, 2);
            Set(input, BytesPerSecond, rate * 2);
            writer.SetInputMediaType(stream, input, IntPtr.Zero);
            writer.BeginWriting();

            var bytes = new byte[sourceRate * 2]; // sekunda dźwięku
            long written = 0;
            bool end = false;
            while (!end)
            {
                ct.ThrowIfCancellationRequested();
                int read = pcm.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
                end = read < bytes.Length;
                var samples = resampler.Process(MemoryMarshal.Cast<byte, short>(bytes.AsSpan(0, read & ~1)), end);
                if (samples.Length > 0) written = Write(writer, stream, samples, written, rate);
            }
            writer.DoFinalize();
        }
        finally
        {
            if (writer is not null) Marshal.FinalReleaseComObject(writer); // zamyka plik
            MFShutdown();
        }
    }

    private static long Write(IMFSinkWriter writer, int stream, short[] samples, long written, int rate)
    {
        int size = samples.Length * 2;
        Check(MFCreateMemoryBuffer(size, out var buffer));
        Check(MFCreateSample(out var sample));
        try
        {
            buffer.Lock(out var data, IntPtr.Zero, IntPtr.Zero);
            Marshal.Copy(samples, 0, data, samples.Length);
            buffer.Unlock();
            buffer.SetCurrentLength(size);
            sample.AddBuffer(buffer);
            sample.SetSampleTime(written * 10_000_000 / rate);
            sample.SetSampleDuration(samples.Length * 10_000_000L / rate);
            writer.WriteSample(stream, sample);
        }
        finally
        {
            Marshal.ReleaseComObject(sample);
            Marshal.ReleaseComObject(buffer);
        }
        return written + samples.Length;
    }

    /// <summary>Typ mono o podanym próbkowaniu i przepływności najbliższej <paramref name="bitrate"/>.</summary>
    private static IMFMediaType? OutputType(int rate, int bitrate)
    {
        var mp3 = Mp3;
        if (MFTranscodeGetAudioOutputAvailableTypes(ref mp3, 0x3F, IntPtr.Zero, out var types) < 0) return null;
        types.GetElementCount(out int count);
        IMFMediaType? best = null;
        int bestDistance = int.MaxValue;
        for (int i = 0; i < count; i++)
        {
            types.GetElement(i, out var item);
            if (item is not IMFMediaType type) continue;
            if (Get(type, Channels) != 1 || Get(type, SamplesPerSecond) != rate) continue;
            int distance = Math.Abs(Get(type, BytesPerSecond) * 8 - bitrate);
            if (distance >= bestDistance) continue;
            best = type;
            bestDistance = distance;
        }
        return best;
    }

    private static int Get(IMFMediaType type, Guid key) => type.GetUINT32(ref key, out int v) >= 0 ? v : 0;
    private static void Set(IMFMediaType type, Guid key, int value) => type.SetUINT32(ref key, value);
    private static void Set(IMFMediaType type, Guid key, Guid value) => type.SetGUID(ref key, ref value);
    private static void Check(int hr) => Marshal.ThrowExceptionForHR(hr);

    [DllImport("mfplat.dll")] private static extern int MFStartup(int version, int flags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out IMFMediaType type);
    [DllImport("mfplat.dll")] private static extern int MFCreateSample(out IMFSample sample);
    [DllImport("mfplat.dll")] private static extern int MFCreateMemoryBuffer(int size, out IMFMediaBuffer buffer);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] private static extern int MFCreateSinkWriterFromURL(string url, IntPtr stream, IntPtr attributes, out IMFSinkWriter writer);
    [DllImport("mf.dll")] private static extern int MFTranscodeGetAudioOutputAvailableTypes(ref Guid subType, int flags, IntPtr attributes, out IMFCollection types);

    // W interfejsach COM liczy się kolejność metod. Nieużywane mają nazwy _n; pierwsze 30 pochodzi z IMFAttributes.

    [ComImport, Guid("44ae0fa8-ea31-4109-8d2e-4cae4997c555"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaType
    {
        void _0(); void _1(); void _2(); void _3();
        [PreserveSig] int GetUINT32(ref Guid key, out int value);
        void _5(); void _6(); void _7(); void _8(); void _9(); void _10(); void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17();
        void SetUINT32(ref Guid key, int value);
        void _19(); void _20();
        void SetGUID(ref Guid key, ref Guid value);
    }

    [ComImport, Guid("c40a00f2-b93a-4d80-ae8c-5a1c634f58e4"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSample
    {
        void _0(); void _1(); void _2(); void _3(); void _4(); void _5(); void _6(); void _7(); void _8(); void _9();
        void _10(); void _11(); void _12(); void _13(); void _14(); void _15(); void _16(); void _17(); void _18(); void _19();
        void _20(); void _21(); void _22(); void _23(); void _24(); void _25(); void _26(); void _27(); void _28(); void _29();
        void GetSampleFlags(); void SetSampleFlags(); void GetSampleTime();
        void SetSampleTime(long time);
        void GetSampleDuration();
        void SetSampleDuration(long duration);
        void GetBufferCount(); void GetBufferByIndex(); void ConvertToContiguousBuffer();
        void AddBuffer(IMFMediaBuffer buffer);
    }

    [ComImport, Guid("045FA593-8799-42b8-BC8D-8968C6453507"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFMediaBuffer
    {
        void Lock(out IntPtr data, IntPtr maxLength, IntPtr currentLength);
        void Unlock();
        void GetCurrentLength();
        void SetCurrentLength(int length);
    }

    [ComImport, Guid("5BC8A76B-869A-46a3-9B03-FA218A66AEBE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFCollection
    {
        void GetElementCount(out int count);
        void GetElement(int index, [MarshalAs(UnmanagedType.IUnknown)] out object item);
    }

    [ComImport, Guid("3137f1cd-fe5e-4805-a5d8-fb477448cb3d"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMFSinkWriter
    {
        void AddStream(IMFMediaType type, out int index);
        void SetInputMediaType(int index, IMFMediaType type, IntPtr parameters);
        void BeginWriting();
        void WriteSample(int index, IMFSample sample);
        void SendStreamTick(); void PlaceMarker(); void NotifyEndOfSegment(); void Flush();
        void DoFinalize();
    }
}

/// <summary>Podnosi próbkowanie całkowitą liczbę razy filtrem sinc z oknem Hanna; dźwięk nie dostaje metalicznych odbić.</summary>
internal sealed class Upsampler
{
    private const int Half = 12;
    private readonly int _factor;
    private readonly float[][] _taps;
    private readonly List<short> _buffer = new(new short[Half]);

    public Upsampler(int factor)
    {
        _factor = factor;
        _taps = Enumerable.Range(0, factor).Select(phase =>
        {
            var taps = new float[2 * Half];
            for (int i = 0; i < taps.Length; i++)
            {
                double x = i - (Half - 1) - (double)phase / factor;
                double sinc = x == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);
                taps[i] = (float)(sinc * (0.5 + 0.5 * Math.Cos(Math.PI * x / Half)));
            }
            float sum = taps.Sum();
            return taps.Select(t => t / sum).ToArray();
        }).ToArray();
    }

    public short[] Process(ReadOnlySpan<short> input, bool end)
    {
        if (_factor == 1) return input.ToArray();
        foreach (var s in input) _buffer.Add(s);
        if (end) _buffer.AddRange(new short[Half]);
        int count = Math.Max(0, _buffer.Count - 2 * Half);
        var output = new short[count * _factor];
        var source = CollectionsMarshal.AsSpan(_buffer);
        for (int n = 0; n < count; n++)
            for (int phase = 0; phase < _factor; phase++)
            {
                float sum = 0;
                var taps = _taps[phase];
                for (int i = 0; i < taps.Length; i++) sum += taps[i] * source[n + 1 + i];
                output[n * _factor + phase] = (short)Math.Clamp(MathF.Round(sum), short.MinValue, short.MaxValue);
            }
        _buffer.RemoveRange(0, count);
        return output;
    }
}
