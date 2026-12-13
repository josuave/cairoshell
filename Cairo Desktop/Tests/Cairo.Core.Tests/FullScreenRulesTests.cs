using Cairo.Core.FullScreen;
using Xunit;

namespace Cairo.Core.Tests
{
    public class FullScreenRulesTests
    {
        private static readonly Bounds Monitor1 = new Bounds(0, 0, 1920, 1080);
        private static readonly Bounds Monitor2 = new Bounds(1920, 0, 3840, 1080);

        // Maximized windows with a frame overhang the monitor by the border width.
        private static readonly Bounds MaximizedOn1 = new Bounds(-8, -8, 1928, 1088);

        private static WindowFacts<string> W(string id, bool zoomed, Bounds? outer, Bounds screen, string screenName = "M1", bool isVirtual = false) =>
            new WindowFacts<string>(id, zoomed, outer, screen, screenName, isVirtual);

        [Fact]
        public void Frameless_fullscreen_is_fullscreen() =>
            Assert.False(FullScreenRules.IsMaximizedNotFullScreen(W("game", true, Monitor1, Monitor1)));

        [Fact]
        public void Maximized_framed_window_is_not_fullscreen() =>
            Assert.True(FullScreenRules.IsMaximizedNotFullScreen(W("edge", true, MaximizedOn1, Monitor1)));

        [Fact]
        public void Not_zoomed_is_never_treated_as_maximized() =>
            Assert.False(FullScreenRules.IsMaximizedNotFullScreen(W("video", false, MaximizedOn1, Monitor1)));

        [Fact]
        public void Failed_GetWindowRect_keeps_old_behaviour() =>
            Assert.False(FullScreenRules.IsMaximizedNotFullScreen(W("x", true, null, Monitor1)));

        [Fact]
        public void Genuine_fullscreen_app_is_picked_as_is()
        {
            var game = W("game", false, Monitor1, Monitor1);
            Assert.Same(game, FullScreenRules.PickFullScreenApp(game, new[] { game }, "M1"));
        }

        [Fact]
        public void Maximized_window_alone_is_ignored()
        {
            var edge = W("edge", true, MaximizedOn1, Monitor1);
            Assert.Null(FullScreenRules.PickFullScreenApp(edge, new[] { edge }, "M1"));
        }

        [Fact]
        public void Maximized_window_defers_to_genuine_fullscreen_on_same_screen()
        {
            var edge = W("edge", true, MaximizedOn1, Monitor1);
            var video = W("video", false, Monitor1, Monitor1);
            Assert.Same(video, FullScreenRules.PickFullScreenApp(edge, new[] { edge, video }, "M1"));
        }

        [Fact]
        public void Fullscreen_on_another_screen_does_not_count()
        {
            var edge = W("edge", true, MaximizedOn1, Monitor1);
            var game2 = W("game", false, Monitor2, Monitor2, "M2");
            Assert.Null(FullScreenRules.PickFullScreenApp(edge, new[] { edge, game2 }, "M1"));
        }

        [Fact]
        public void Fullscreen_spanning_virtual_screen_counts_everywhere()
        {
            var edge = W("edge", true, MaximizedOn1, Monitor1);
            var span = W("span", false, new Bounds(0, 0, 3840, 1080), new Bounds(0, 0, 3840, 1080), "VIRTUAL", isVirtual: true);
            Assert.Same(span, FullScreenRules.PickFullScreenApp(edge, new[] { edge, span }, "M1"));
        }
    }
}
