using System;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace CaptureApp;

internal static class Images
{
    internal static BitmapSource Load(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnDemand);
        var frame = decoder.Frames[0];
        if ((long)frame.PixelWidth * frame.PixelHeight > 100_000_000)
            throw new InvalidDataException("Слишком большое изображение. Выберите файл до 100 Мп.");

        // Copy the pixels before closing the input file. Newly encoded exports contain no input metadata.
        var source = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
        var copy = new WriteableBitmap(source);
        copy.Freeze();
        var result = Orient(copy, Orientation(frame));
        result.Freeze();
        return result;
    }

    private static int Orientation(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is BitmapMetadata meta)
            {
                string query = meta.Format == "jpg" ? "/app1/ifd/{ushort=274}" : "/ifd/{ushort=274}";
                if (meta.GetQuery(query) is ushort value) return value;
            }
        }
        catch (NotSupportedException) { }
        catch (ArgumentException) { }
        catch (System.Runtime.InteropServices.COMException) { }
        return 1;
    }

    private static BitmapSource Orient(BitmapSource pixels, int orientation)
    {
        Transform transform = orientation switch
        {
            2 => new ScaleTransform(-1, 1),
            3 => new RotateTransform(180),
            4 => new ScaleTransform(1, -1),
            5 => new MatrixTransform(0, 1, 1, 0, 0, 0),
            6 => new RotateTransform(90),
            7 => new MatrixTransform(0, -1, -1, 0, 0, 0),
            8 => new RotateTransform(270),
            _ => null
        };
        return transform == null ? pixels : new TransformedBitmap(pixels, transform);
    }

    private static void Encode(BitmapSource image, Stream stream)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(stream);
    }

    internal static void Copy(BitmapSource image)
    {
        using var png = new MemoryStream();
        Encode(image, png);
        png.Position = 0;
        var data = new DataObject();
        data.SetImage(image);
        data.SetData("PNG", png, false);
        Clipboard.SetDataObject(data, true);
    }

    internal static void SavePng(BitmapSource image, string path)
    {
        var temp = Path.Combine(Path.GetDirectoryName(path), "." + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                Encode(image, stream);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal static void SelfTest()
    {
        var path = Path.Combine(Path.GetTempPath(), "snapvik-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            var original = BitmapSource.Create(2, 1, 96, 96, PixelFormats.Bgra32, null,
                new byte[] { 1, 2, 255, 255, 20, 200, 80, 128 }, 8);
            SavePng(original, path);
            SavePng(Orient(original, 6), path);
            var result = Load(path);
            var check = new byte[8];
            result.CopyPixels(check, 4, 0);
            if (result.PixelWidth != 1 || result.PixelHeight != 2 || check[2] != 255 || check[7] != 128)
                throw new InvalidDataException("PNG round trip failed.");
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }
}
