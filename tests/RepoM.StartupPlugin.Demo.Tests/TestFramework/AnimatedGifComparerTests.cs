namespace RepoM.StartupPlugin.Demo.Tests.TestFramework;

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AwesomeAssertions;
using VerifyTests;
using Xunit;

public class AnimatedGifComparerTests
{
    [WpfFact]
    public async Task Compare_ShouldApplyPerceptualToleranceToFirstFrame()
    {
        byte[] expected = CreateGif();

        CompareResult withinTolerance = await CompareAsync(CreateGif(changedPixels: 5), expected);
        CompareResult outsideTolerance = await CompareAsync(CreateGif(showPattern: false), expected);

        withinTolerance.IsEqual.Should().BeTrue(withinTolerance.Message ?? string.Empty);
        outsideTolerance.IsEqual.Should().BeFalse();
    }

    [WpfFact]
    public async Task Compare_ShouldIgnoreLaterFramesAndAnimationMetadata()
    {
        byte[] expected = CreateGif();
        byte[] differentAnimation = CreateGif(secondFrame: true, delay: 50);

        differentAnimation.Should().NotEqual(expected);
        (await CompareAsync(differentAnimation, expected)).IsEqual.Should().BeTrue();
    }

    [WpfFact]
    public async Task Compare_ShouldAcceptIdenticalUniformFirstFrames()
    {
        byte[] expected = CreateGif(showPattern: false);

        (await CompareAsync(expected, expected)).IsEqual.Should().BeTrue();
    }

    private static async Task<CompareResult> CompareAsync(byte[] received, byte[] verified)
    {
        using var receivedStream = new MemoryStream(received);
        using var verifiedStream = new MemoryStream(verified);
        return await AnimatedGifComparer.CompareAsync(receivedStream, verifiedStream, new Dictionary<string, object>());
    }

    private static byte[] CreateGif(int changedPixels = 0, bool showPattern = true, bool secondFrame = false, ushort delay = 4)
    {
        const int size = 64;
        var pixels = new byte[size * size * 4];
        for (var offset = 0; offset < pixels.Length; offset += 4)
        {
            pixels[offset] = 100;
            pixels[offset + 1] = 100;
            pixels[offset + 2] = 100;
            pixels[offset + 3] = 255;
        }

        for (var index = 0; index < changedPixels; index++)
        {
            pixels[(((8 * size) + 8 + index) * 4) + 2] = 140;
        }

        for (var y = 16; showPattern && y < 48; y++)
        {
            for (var x = 16; x < 48; x++)
            {
                if (x < 24 || x >= 40)
                {
                    pixels.AsSpan(((y * size) + x) * 4, 3).Fill(230);
                }
            }
        }

        BitmapSource first = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
        var frames = new List<(BitmapSource Image, Int32Rect Region, ushort DelayCentiseconds)>
        {
            (first, new Int32Rect(0, 0, size, size), delay),
        };
        if (secondFrame)
        {
            pixels.AsSpan().Fill(255);
            BitmapSource second = BitmapSource.Create(size, size, 96, 96, PixelFormats.Bgra32, null, pixels, size * 4);
            frames.Add((second, new Int32Rect(0, 0, size, size), delay));
        }

        return AnimatedGifWriter.Write(size, size, frames);
    }
}
