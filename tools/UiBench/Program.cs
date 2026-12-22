using System;
using System.IO;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Nullscent;

// Run only in the separate UiBench output. Excludes Update, Present and readback.
sealed class BenchGame : Game1
{
    const int Samples = 1200;
    readonly double[] times = new double[Samples];
    readonly long[] bytes = new long[Samples];
    int frame, phase;
    TimeSpan ready = TimeSpan.FromSeconds(1);
    [STAThread]
    static void Main(string[] args)
    {
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);
        int width = args.Length == 2 ? int.Parse(args[0]) : 1360;
        int height = args.Length == 2 ? int.Parse(args[1]) : 768;
        if (File.Exists("settings.json") && !File.Exists(".bench"))
            throw new InvalidOperationException("Use a clean benchmark output directory.");
        File.WriteAllText(".bench", "");
        File.WriteAllText("settings.json", JsonSerializer.Serialize(new {
            WindowWidth = width, WindowHeight = height, Fullscreen = false,
            VSync = false, FrameLimiter = 6, MyPcSucks = true, MasterVolume = 0
        }));
        using var game = new BenchGame();
        game.Run();
    }

    protected override void Draw(GameTime time)
    {
        long start = GC.GetAllocatedBytesForCurrentThread();
        long ticks = Stopwatch.GetTimestamp();
        base.Draw(time);
        if (time.TotalGameTime < ready) return;
        times[frame] = Stopwatch.GetElapsedTime(ticks).TotalMilliseconds;
        bytes[frame++] = GC.GetAllocatedBytesForCurrentThread() - start;
        if (frame != Samples) return;
        Array.Sort(times);
        Array.Sort(bytes);
        string name = phase == 0 ? "main" : "settings";
        Console.WriteLine($"BENCH {WindowWidth}x{WindowHeight} {name} Draw ms p50={times[599]:F4} p99={times[1187]:F4} B p50={bytes[599]} p99={bytes[1187]}");
        int w = GraphicsDevice.PresentationParameters.BackBufferWidth;
        int h = GraphicsDevice.PresentationParameters.BackBufferHeight;
        var pixels = new Color[w*h];
        GraphicsDevice.GetBackBufferData(pixels);
        using var tex = new Texture2D(GraphicsDevice,w,h);
        tex.SetData(pixels);
        using var f = File.Create($"{name}-{w}x{h}.png");
        tex.SaveAsPng(f,w,h);
        if (phase++ == 0)
        {
            frame = 0;
            ToggleSettingsOverlay();
            ready = time.TotalGameTime + TimeSpan.FromSeconds(1);
        }
        else Exit();
    }
}
