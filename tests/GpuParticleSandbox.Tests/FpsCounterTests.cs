using GpuParticleSandbox;
using Xunit;

namespace GpuParticleSandbox.Tests;

public sealed class FpsCounterTests
{
    // Tick counts are chosen so a window closes on an exact frame: 60 frames at 166,667 ticks sum to just over 1 s,
    // and 31 frames at 333,333 ticks sum to just over 1 s (30 frames fall short).
    private static readonly TimeSpan Frame60Fps = TimeSpan.FromTicks(166_667);
    private static readonly TimeSpan Frame30Fps = TimeSpan.FromTicks(333_333);
    private const int FramesPer60FpsWindow = 60;
    private const int FramesPer30FpsWindow = 31;

    [Fact]
    public void FirstWindowAt60Fps_ReportsSixtyFps()
    {
        var clock = new ManualClock();
        var counter = new FpsCounter(0.1, clock.Read);

        // Time before the first Tick must not count toward the first window.
        clock.Advance(TimeSpan.FromSeconds(5));
        counter.Tick();

        RunFrames(counter, clock, Frame60Fps, FramesPer60FpsWindow - 1);
        Assert.Equal(0.0, counter.AverageFps);

        RunFrames(counter, clock, Frame60Fps, 1);
        Assert.InRange(counter.AverageFps, 59.99, 60.01);
        Assert.InRange(counter.AverageFrameTimeMs, 16.66, 16.68);
    }

    [Fact]
    public void StepChangeFrom60To30Fps_BlendsTowardNewRate()
    {
        var clock = new ManualClock();
        var counter = new FpsCounter(0.1, clock.Read);
        counter.Tick();
        RunFrames(counter, clock, Frame60Fps, FramesPer60FpsWindow);
        Assert.InRange(counter.AverageFps, 59.99, 60.01);

        // One 30 FPS window: 0.9 * 60 + 0.1 * 30 = 57.
        RunFrames(counter, clock, Frame30Fps, FramesPer30FpsWindow);
        Assert.InRange(counter.AverageFps, 56.99, 57.01);

        // Further 30 FPS windows keep converging toward 30.
        double previous = counter.AverageFps;
        for (int i = 0; i < 50; i++)
        {
            RunFrames(counter, clock, Frame30Fps, FramesPer30FpsWindow);
            Assert.True(counter.AverageFps < previous, "Average should keep falling toward 30 FPS");
            previous = counter.AverageFps;
        }
        Assert.InRange(counter.AverageFps, 29.5, 30.5);
    }

    [Fact]
    public void Reset_ClearsAveragesAndSeedsNextWindow()
    {
        var clock = new ManualClock();
        var counter = new FpsCounter(0.1, clock.Read);
        counter.Tick();
        RunFrames(counter, clock, Frame60Fps, FramesPer60FpsWindow);
        Assert.InRange(counter.AverageFps, 59.99, 60.01);

        counter.Reset();
        Assert.Equal(0.0, counter.AverageFps);
        Assert.Equal(0.0, counter.AverageFrameTimeMs);

        // The next window must seed the average, not blend with the pre-reset 60 FPS value.
        counter.Tick();
        RunFrames(counter, clock, Frame30Fps, FramesPer30FpsWindow);
        Assert.InRange(counter.AverageFps, 29.99, 30.01);
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(0.5)]
    [InlineData(1.0)]
    public void Constructor_AcceptsSmoothingWithinBounds(double smoothingFactor)
    {
        var exception = Record.Exception(() => new FpsCounter(smoothingFactor));
        Assert.Null(exception);
    }

    [Theory]
    [InlineData(-0.1)]
    [InlineData(1.1)]
    public void Constructor_RejectsSmoothingOutsideBounds(double smoothingFactor)
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(() => new FpsCounter(smoothingFactor));
        Assert.Equal("smoothingFactor", exception.ParamName);
    }

    private static void RunFrames(FpsCounter counter, ManualClock clock, TimeSpan frameTime, int frames)
    {
        for (int i = 0; i < frames; i++)
        {
            clock.Advance(frameTime);
            counter.Tick();
        }
    }

    private sealed class ManualClock
    {
        public TimeSpan Now { get; private set; }

        public TimeSpan Read() => Now;

        public void Advance(TimeSpan by) => Now += by;
    }
}
