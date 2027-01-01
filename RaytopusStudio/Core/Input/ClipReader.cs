using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using RaytopusStudio.Core.Lighting;

namespace RaytopusStudio.Core.Input;

// videoyu Windows'un çözücüsüyle bir kez okur, ses açılmaz
public static class ClipReader
{
    const int W = LightClip.W, H = LightClip.H, Fine = 4;
    const long MaxPixels = 7680L * 4320;

    public static readonly string[] Pictures = { ".gif", ".png", ".jpg", ".jpeg", ".bmp" };

    public static LightClip Read(string path, CancellationToken stop = default)
    {
        var shots = Pictures.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase) ? Picture(path, stop) : Video(path, stop);
        if (shots.Count == 0) throw new InvalidDataException(T("There is no picture in this file"));
        double length = Math.Min(shots[^1].End, LightClip.MaxSeconds);
        int count = shots.Count == 1 ? 1 : Math.Clamp((int)Math.Round(length * LightClip.Fps), 1, LightClip.MaxFrames);
        var data = new byte[count * LightClip.FrameBytes];
        for (int i = 0, at = 0; i < count; i++)
        {
            while (at < shots.Count - 1 && shots[at].End <= (i + .5) / LightClip.Fps) at++;
            shots[at].Cells.CopyTo(data, i * LightClip.FrameBytes);
        }
        return new LightClip(data);
    }

    // row: satırı verilen diziye BGRA olarak yazar
    static byte[] Shrink(int width, int height, Action<int, byte[]> row)
    {
        var line = new byte[width * 4];
        var sum = new int[LightClip.FrameBytes];
        for (int y = 0; y < H * Fine; y++)
        {
            row((int)((y + .5) * height / (H * Fine)), line);
            for (int x = 0; x < W * Fine; x++)
            {
                int from = (int)((x + .5) * width / (W * Fine)) * 4, to = (y / Fine * W + x / Fine) * 3;
                sum[to] += line[from + 2];
                sum[to + 1] += line[from + 1];
                sum[to + 2] += line[from];
            }
        }
        return Array.ConvertAll(sum, v => (byte)(v / (Fine * Fine)));
    }

    static List<(byte[] Cells, double End)> Picture(string path, CancellationToken stop)
    {
        using var file = File.OpenRead(path);
        BitmapDecoder d;
        try { d = BitmapDecoder.Create(file, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None); }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or COMException or ArgumentException) { throw new InvalidDataException(T("Windows can't open this file"), ex); }

        int w = Math.Max(Number(d.Metadata, "/logscrdesc/Width"), d.Frames[0].PixelWidth), h = Math.Max(Number(d.Metadata, "/logscrdesc/Height"), d.Frames[0].PixelHeight);
        if ((long)w * h > MaxPixels) throw new InvalidDataException(T("The picture is too large"));
        var canvas = new byte[w * h * 4];
        var shots = new List<(byte[], double)>();
        double end = 0;
        foreach (var f in d.Frames)
        {
            stop.ThrowIfCancellationRequested();
            var meta = f.Metadata as BitmapMetadata;
            int left = Number(meta, "/imgdesc/Left"), top = Number(meta, "/imgdesc/Top"), delay = Number(meta, "/grctlext/Delay"), after = Number(meta, "/grctlext/Disposal");
            int fw = Math.Min(f.PixelWidth, w - left), fh = Math.Min(f.PixelHeight, h - top);
            if (fw < 1 || fh < 1) continue;
            var before = after == 3 ? (byte[])canvas.Clone() : null;
            var px = new byte[fw * fh * 4];
            new FormatConvertedBitmap(f, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(0, 0, fw, fh), px, fw * 4, 0);
            for (int i = 0; i < fw * fh; i++)
            {
                int alpha = px[i * 4 + 3], to = ((top + i / fw) * w + left + i % fw) * 4;
                for (int c = 0; c < 3; c++) canvas[to + c] = (byte)((px[i * 4 + c] * alpha + canvas[to + c] * (255 - alpha)) / 255);
            }
            end += delay <= 1 ? .1 : delay / 100.0;
            shots.Add((Shrink(w, h, (y, line) => Buffer.BlockCopy(canvas, y * w * 4, line, 0, w * 4)), end));
            if (end >= LightClip.MaxSeconds) break;
            if (before != null) canvas = before;
            else if (after == 2) for (int y = 0; y < fh; y++) Array.Clear(canvas, ((top + y) * w + left) * 4, fw * 4);
        }
        return shots;
    }

    static int Number(ImageMetadata? m, string query)
    {
        try { return m is BitmapMetadata b && b.GetQuery(query) is { } v ? Convert.ToInt32(v) : 0; }
        catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or ArgumentException or COMException) { return 0; }
    }

    [DllImport("mfplat")] static extern int MFStartup(int version, int flags);
    [DllImport("mfplat")] static extern int MFShutdown();
    [DllImport("mfplat")] static extern int MFCreateAttributes(out IntPtr attributes, int size);
    [DllImport("mfplat")] static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfreadwrite", CharSet = CharSet.Unicode)] static extern int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IntPtr reader);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetInt(IntPtr o, in Guid key, out int value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetLong(IntPtr o, in Guid key, out long value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetInt(IntPtr o, in Guid key, int value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetLong(IntPtr o, in Guid key, long value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetGuid(IntPtr o, in Guid key, in Guid value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Select(IntPtr o, int stream, int on);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int GetType(IntPtr o, int stream, out IntPtr type);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int SetType(IntPtr o, int stream, IntPtr reserved, IntPtr type);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ReadSample(IntPtr o, int stream, int control, out int actual, out int flags, out long time, out IntPtr sample);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int ToBuffer(IntPtr o, out IntPtr buffer);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Lock(IntPtr o, out IntPtr data, out int max, out int length);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Unlock(IntPtr o);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)] delegate int Remove(IntPtr o, in Guid key);

    static readonly Guid Processing = new("0f81da2c-b537-4672-a8b2-a681b17307a3"), Major = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f"), Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5"),
        VideoType = new("73646976-0000-0010-8000-00aa00389b71"), Rgb32 = new("00000016-0000-0010-8000-00aa00389b71"), FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d"), FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0"), Rotation = new("c380465d-2271-428c-9b83-ecea3b4a85c1"), Stride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");

    const int FirstVideo = unchecked((int)0xFFFFFFFC), AllStreams = unchecked((int)0xFFFFFFFE), Failed = 1, Ended = 2, TypeChanged = 0x20;

    static F Call<F>(IntPtr o, int slot) where F : Delegate => Marshal.GetDelegateForFunctionPointer<F>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(o), slot * IntPtr.Size));

    static void Ok(int result)
    {
        if (result < 0) throw new InvalidDataException(T("Windows can't open this file"), Marshal.GetExceptionForHR(result));
    }

    static void Free(ref IntPtr o)
    {
        if (o != 0) Marshal.Release(o);
        o = 0;
    }

    static List<(byte[] Cells, double End)> Video(string path, CancellationToken stop)
    {
        IntPtr options = 0, reader = 0, type = 0;
        // Windows'un N sürümlerinde bu kitaplıklar olmayabilir
        try { Ok(MFStartup(0x20070, 1)); }
        catch (DllNotFoundException ex) { throw new InvalidDataException(T("Windows can't open this file"), ex); }
        try
        {
            Ok(MFCreateAttributes(out options, 1));
            Ok(Call<SetInt>(options, 21)(options, Processing, 1));
            Ok(MFCreateSourceReaderFromURL(Path.GetFullPath(path), options, out reader));
            Call<Select>(reader, 4)(reader, AllStreams, 0);
            Ok(Call<Select>(reader, 4)(reader, FirstVideo, 1));
            var (sw, sh, _) = Size(reader);
            if (Turned(reader)) (sw, sh) = (sh, sw);
            Ok(MFCreateMediaType(out type));
            Ok(Call<SetGuid>(type, 24)(type, Major, VideoType));
            Ok(Call<SetGuid>(type, 24)(type, Subtype, Rgb32));
            // küçültmeyi ve kare seyreltmeyi Windows yapar, olmazsa tam boy okunur
            Ok(Call<SetLong>(type, 22)(type, FrameSize, Small(sw, sh)));
            Ok(Call<SetLong>(type, 22)(type, FrameRate, ((long)LightClip.Fps << 32) | 1));
            if (Call<SetType>(reader, 7)(reader, FirstVideo, 0, type) < 0)
            {
                Call<Remove>(type, 19)(type, FrameSize);
                Call<Remove>(type, 19)(type, FrameRate);
                Ok(Call<SetType>(reader, 7)(reader, FirstVideo, 0, type));
            }

            var (w, h, stride) = Size(reader);
            var read = Call<ReadSample>(reader, 9);
            var shots = new List<(byte[], double)>();
            byte[]? last = null;
            double next = 0, now = 0;
            while (true)
            {
                stop.ThrowIfCancellationRequested();
                Ok(read(reader, FirstVideo, 0, out _, out int flags, out long time, out var sample));
                try
                {
                    if ((flags & Failed) != 0) break;
                    if ((flags & TypeChanged) != 0) (w, h, stride) = Size(reader);
                    if (sample != 0)
                    {
                        now = time / 1e7;
                        if (now >= LightClip.MaxSeconds) { now = LightClip.MaxSeconds; break; }
                        // gerekenden sık kareler küçültülmez
                        if (now >= next - .001)
                        {
                            if (last != null) shots.Add((last, now));
                            last = Cells(sample, w, h, stride);
                            next = now + 1.0 / LightClip.Fps - .005;
                        }
                    }
                    if ((flags & Ended) != 0) break;
                }
                finally { Free(ref sample); }
            }
            if (last != null) shots.Add((last, Math.Max(now, shots.Count > 0 ? shots[^1].Item2 : 0) + 1.0 / LightClip.Fps));
            return shots;
        }
        finally
        {
            Free(ref type);
            Free(ref reader);
            Free(ref options);
            MFShutdown();
        }
    }

    // oran korunur, yoksa Windows siyah şerit ekler
    static long Small(int w, int h)
    {
        double k = Math.Min(1, Math.Max(W * Fine / (double)w, H * Fine / (double)h));
        return ((long)Even(w * k) << 32) | (uint)Even(h * k);
        static int Even(double v) => Math.Max(2, (int)Math.Round(v / 2) * 2);
    }

    // telefonda dik çekilen video yan kaydedilir
    static bool Turned(IntPtr reader)
    {
        Ok(Call<GetType>(reader, 6)(reader, FirstVideo, out var type));
        try { return Call<GetInt>(type, 7)(type, Rotation, out int angle) >= 0 && angle is 90 or 270; }
        finally { Free(ref type); }
    }

    static (int W, int H, int Stride) Size(IntPtr reader)
    {
        Ok(Call<GetType>(reader, 6)(reader, FirstVideo, out var type));
        try
        {
            Ok(Call<GetLong>(type, 8)(type, FrameSize, out long size));
            int w = (int)(size >> 32), h = (int)size;
            if (w < 1 || h < 1 || (long)w * h > MaxPixels) throw new InvalidDataException(T("The picture is too large"));
            return (w, h, Call<GetInt>(type, 7)(type, Stride, out int stride) >= 0 && Math.Abs((long)stride) >= w * 4L ? stride : w * 4);
        }
        finally { Free(ref type); }
    }

    static byte[] Cells(IntPtr sample, int w, int h, int stride)
    {
        Ok(Call<ToBuffer>(sample, 41)(sample, out var buffer));
        try
        {
            Ok(Call<Lock>(buffer, 3)(buffer, out var data, out _, out int length));
            try
            {
                if (length < (long)Math.Abs(stride) * (h - 1) + w * 4) throw new InvalidDataException(T("Windows can't open this file"));
                return Shrink(w, h, (y, line) => Marshal.Copy(data + (nint)Math.Abs(stride) * (stride < 0 ? h - 1 - y : y), line, 0, w * 4));
            }
            finally { Call<Unlock>(buffer, 4)(buffer); }
        }
        finally { Free(ref buffer); }
    }
}
