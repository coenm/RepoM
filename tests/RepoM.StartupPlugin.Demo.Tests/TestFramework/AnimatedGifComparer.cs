namespace RepoM.StartupPlugin.Demo.Tests.TestFramework;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shipwreck.Phash;
using Shipwreck.Phash.Imaging;
using VerifyTests;

internal static class AnimatedGifComparer
{
    internal static Task<CompareResult> CompareAsync(
        Stream received,
        Stream verified,
        IReadOnlyDictionary<string, object> context)
    {
        using MemoryStream actualPng = FirstFrameAsPng(received);
        using MemoryStream expectedPng = FirstFrameAsPng(verified);
        ByteImage actual = GetLuminanceImage(actualPng, out byte[] actualPixels);
        ByteImage expected = GetLuminanceImage(expectedPng, out byte[] expectedPixels);

        // Uniform frames have no features for pHash to correlate, even when identical.
        if (actual.Width == expected.Width && actual.Height == expected.Height &&
            actualPixels.AsSpan().SequenceEqual(expectedPixels))
        {
            return Task.FromResult(CompareResult.Equal);
        }

        bool matches = ImagePhash.CompareImages(
            actual, expected, out float similarity,
            sigma: 3.5f, gamma: 1, numberOfAngles: 180, threshold: 0.80f);
        return Task.FromResult(matches
            ? CompareResult.Equal
            : CompareResult.NotEqual($"First frame perceptual similarity {similarity:F3} is below 0.800."));
    }

    private static MemoryStream FirstFrameAsPng(Stream gif)
    {
        if (gif.CanSeek)
        {
            gif.Position = 0;
        }

        var decoder = new GifBitmapDecoder(gif, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(decoder.Frames[0]);
        var png = new MemoryStream();
        encoder.Save(png);
        png.Position = 0;
        return png;
    }

    private static ByteImage GetLuminanceImage(Stream png, out byte[] pixels)
    {
        var decoder = new PngBitmapDecoder(png, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var scaled = new TransformedBitmap(decoder.Frames[0], new ScaleTransform(0.25, 0.25));
        var luminance = new FormatConvertedBitmap(scaled, PixelFormats.Gray8, null, 0);
        int width = luminance.PixelWidth;
        int height = luminance.PixelHeight;
        pixels = new byte[width * height];
        luminance.CopyPixels(pixels, width, 0);
        return new ByteImage(width, height, pixels);
    }
}
