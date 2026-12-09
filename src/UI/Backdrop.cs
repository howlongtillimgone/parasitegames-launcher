using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using ParasiteGames.Launcher.Core;

// Backdrop.cs: the animated picture that sits behind every page (one Backdrop in the main window; pages only
// tell it what to show through Show / SetTheme / ShowVideo). It is a stack of layers in one Grid. From the back:
//   1. two pictures (a and b) that cross-fade, each with a slow zoom-and-drift (Ken Burns)
//   2. an optional muted gameplay video
//   3. a dimming layer and two dark gradients (left and bottom) that keep the words readable
//   4. the theme's own effects: gold glow + sparkles (RNG Quest) or smoke + creeping veins (horror)
//   5. a vignette and moving film grain on top.
// Everything that moves checks "motion" (Settings > Reduce motion) and stands still when it is off.
namespace ParasiteGames.Launcher.UI
{
    /// <summary>
    /// The moving picture behind every page, in the Blackthorn loading screen's spirit: the art drifts and slowly zooms (Ken
    /// Burns), smoke rolls along the floor in two layers, red veins creep in from the corners and pulse, the light flickers
    /// now and then, and film grain sits over it all. Reduce motion (Settings) stills everything.
    /// </summary>
    public class Backdrop : Grid
    {
        // The two pictures take turns: the new one fades in on top of the old one, then they swap roles.
        readonly Grid pictures = new Grid();
        readonly Image a = Pic(), b = Pic();
        bool aFront = true;   // which of a / b is the one on top now
        readonly Rectangle dim = new Rectangle { Fill = Ui.B("#0B0909"), Opacity = 0.3 };   // its opacity is the page's "darkness"
        readonly Rectangle smokeBack, smokeFront, grain;
        readonly Image veinsL, veinsR;
        readonly ImageBrush grainBrush;
        readonly DispatcherTimer grainTimer, flickerTimer;
        readonly Random rnd = new Random();
        bool motion = true;
        ImageSource current;      // the picture showing now (so asking for the same one again does nothing)
        string theme = "horror";  // "horror" or "gold"
        readonly Canvas sparkles = new Canvas { IsHitTestVisible = false, Opacity = 0 };
        readonly Rectangle warm = new Rectangle { IsHitTestVisible = false, Opacity = 0 };
        readonly MediaElement video = new MediaElement { LoadedBehavior = MediaState.Manual, UnloadedBehavior = MediaState.Close, IsMuted = true,
                                                         Stretch = Stretch.UniformToFill, Opacity = 0, IsHitTestVisible = false };
        Uri videoUri;

        // A picture layer. It starts invisible and slightly zoomed in (1.06) so the drift never shows an edge.
        // Its RenderTransform is a group: [0] the zoom, [1] the drift (used by KenBurns).
        static Image Pic() => new Image
        {
            Stretch = Stretch.UniformToFill, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            RenderTransformOrigin = new Point(0.5, 0.5), Opacity = 0,
            RenderTransform = new TransformGroup { Children = { new ScaleTransform(1.06, 1.06), new TranslateTransform() } },
        };

        /// <summary>Builds all the layers (in drawing order, back to front) and the timers. Nothing moves until <see cref="SetMotion"/> runs on Loaded.</summary>
        public Backdrop()
        {
            // Clip so the zoomed, drifting pictures never spill over the top bar.
            ClipToBounds = true;
            Background = Ui.B("#0B0909");
            RenderOptions.SetBitmapScalingMode(a, BitmapScalingMode.HighQuality);
            RenderOptions.SetBitmapScalingMode(b, BitmapScalingMode.HighQuality);
            pictures.Children.Add(a);
            pictures.Children.Add(b);
            Children.Add(pictures);
            // a gameplay loop over the picture, when the game has one (catalog "video"); muted, the music plays instead
            // (MediaElement has no loop option: restart it when it ends. It fades in only once it has really opened.)
            video.MediaEnded += (s, e) => { video.Position = TimeSpan.Zero; video.Play(); };
            video.MediaOpened += (s, e) => Ui.Animate(video, OpacityProperty, 1, 900);
            video.MediaFailed += (s, e) => Log.Write($"backdrop video: {e.ErrorException?.Message}");
            Children.Add(video);
            Children.Add(dim);
            // RNG Quest's theme: a warm glow from below (instead of smoke and veins)
            warm.Fill = new RadialGradientBrush(new GradientStopCollection
            {
                new GradientStop(Color.FromArgb(0x55, 0xE8, 0xA8, 0x30), 0), new GradientStop(Color.FromArgb(0x00, 0xE8, 0xA8, 0x30), 1),
            }) { Center = new Point(0.7, 1.0), GradientOrigin = new Point(0.7, 1.0), RadiusX = 0.8, RadiusY = 0.7 };
            Children.Add(warm);
            // darker to the left (where the words are) and at the bottom
            Children.Add(new Rectangle
            {
                Fill = new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0xEE, 11, 9, 9), 0), new GradientStop(Color.FromArgb(0xA8, 11, 9, 9), 0.38),
                    new GradientStop(Color.FromArgb(0x26, 11, 9, 9), 0.78), new GradientStop(Color.FromArgb(0x10, 11, 9, 9), 1),
                }, 0),
            });
            Children.Add(new Rectangle
            {
                Fill = new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0xB0, 11, 9, 9), 0), new GradientStop(Color.FromArgb(0x00, 11, 9, 9), 0.18),
                    new GradientStop(Color.FromArgb(0x00, 11, 9, 9), 0.42), new GradientStop(Color.FromArgb(0xF4, 11, 9, 9), 1),
                }, 90),
            });
            // Two smoke layers crossing at different speeds (70 s and 46 s per loop) give a bit of depth.
            smokeBack = Smoke("smoke_back.png", 0.30, 70);
            smokeFront = Smoke("smoke_front.png", 0.42, 46);
            Children.Add(smokeBack);
            Children.Add(smokeFront);
            // Veins from the bottom-left and top-right corners, pushed partly off-screen by negative margins.
            veinsL = Veins("veins_left.png",HorizontalAlignment.Left, VerticalAlignment.Bottom, new Thickness(-150, 0, 0, -120));
            veinsR = Veins("veins_right.png", HorizontalAlignment.Right, VerticalAlignment.Top, new Thickness(0, -170, -170, 0));
            Children.Add(veinsL);
            Children.Add(veinsR);
            Children.Add(sparkles);
            // The sparkles are placed across the current width, so make them again when the window is resized.
            SizeChanged += (s, e) => { if (theme == "gold") Sparkle(); };
            // The vignette: clear in the middle, dark at the edges.
            Children.Add(new Rectangle
            {
                IsHitTestVisible = false,
                Fill = new RadialGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.55), new GradientStop(Color.FromArgb(0xB8, 0, 0, 0), 1.0),
                }) { RadiusX = 0.75, RadiusY = 0.85 },
            });
            // Film grain: a small tiled noise picture whose offset jumps to a random spot every 85 ms, which looks like moving grain.
            grainBrush = new ImageBrush(Images.Bundled("grain.png")) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 256, 256), ViewportUnits = BrushMappingMode.Absolute };
            grain = new Rectangle { Fill = grainBrush, Opacity = 0.075, IsHitTestVisible = false };
            Children.Add(grain);

            grainTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(85) };
            grainTimer.Tick += (s, e) => grainBrush.Viewport = new Rect(-rnd.Next(256), -rnd.Next(256), 256, 256);
            // The light flickers first after 9 s, then every 6-15 s at random (the next gap is picked on each tick).
            flickerTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(9) };
            flickerTimer.Tick += (s, e) => { Flicker(); flickerTimer.Interval = TimeSpan.FromSeconds(6 + rnd.Next(10)); };
            // Start the moving parts when the window shows the backdrop, and stop the timers when it goes, so nothing keeps ticking.
            Loaded += (s, e) => SetMotion(Ui.Motion);
            Unloaded += (s, e) => { grainTimer.Stop(); flickerTimer.Stop(); };
        }

        // A strip of tiling smoke along the bottom (520 px tall). SetMotion slides its brush sideways by one tile width
        // (1280 px) per loop, which tiles seamlessly. The loop time rides along in Tag until SetMotion reads it.
        Rectangle Smoke(string file, double opacity, double seconds)
        {
            var brush = new ImageBrush(Images.Bundled(file))
            {
                TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 1280, 520), ViewportUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.Fill, AlignmentY = AlignmentY.Bottom, Transform = new TranslateTransform(),
            };
            var r = new Rectangle { Fill = brush, Height = 520, VerticalAlignment = VerticalAlignment.Bottom, Opacity = opacity, IsHitTestVisible = false };
            r.Tag = seconds;
            return r;
        }

        // One corner of veins. The opacity mask is a soft-edged wipe from the corner outwards: Creep() moves its stops
        // to make the veins grow in. The mask's direction depends on which side the picture is on.
        static Image Veins(string file, HorizontalAlignment h, VerticalAlignment v, Thickness m) => new Image
        {
            Source = Images.Bundled(file), Width = 780, Height = 780, HorizontalAlignment = h, VerticalAlignment = v, Margin = m,
            Opacity = 0.42, IsHitTestVisible = false,
            OpacityMask = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Colors.White, 0), new GradientStop(Colors.White, 1), new GradientStop(Colors.Transparent, 1.15),
            }, h == HorizontalAlignment.Left ? new Point(0, 1) : new Point(1, 0), h == HorizontalAlignment.Left ? new Point(1, 0) : new Point(0, 1)),
        };

        /// <summary>Shows a picture (cross-fading from the last one) and how dark the page wants it.</summary>
        /// <param name="src">The picture. Null keeps the current one, and the same picture again is ignored (no restart of the animation).</param>
        /// <param name="darkness">The dimming layer's opacity, 0 to 1.</param>
        /// <param name="veins">The strength of the corner veins (horror theme; the gold theme hides them).</param>
        public void Show(ImageSource src, double darkness, double veins = 0.42)
        {
            if (src != null && !ReferenceEquals(src, current))
            {
                current = src;
                // The picture that is not on top now becomes the new front one and fades in over the other.
                var front = aFront ? b : a;
                var back = aFront ? a : b;
                aFront = !aFront;
                front.Source = src;
                Panel.SetZIndex(front, 1);
                Panel.SetZIndex(back, 0);
                if (motion)
                {
                    front.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(900)) { EasingFunction = new QuadraticEase() });
                    KenBurns(front);
                }
                else { front.BeginAnimation(OpacityProperty, null); front.Opacity = 1; }
                // A new picture makes the veins grow in again from their corners.
                Creep();
            }
            // Darkness and vein strength ease to the page's values, so changing page never pops.
            Ui.Animate(dim, OpacityProperty, darkness, 500);
            Ui.Animate(veinsL, OpacityProperty, theme == "gold" ? 0 : veins, 800);
            Ui.Animate(veinsR, OpacityProperty, theme == "gold" ? 0 : veins * 0.85, 800);
        }

        // The slow "Ken Burns" move on a picture: zoom between 1.05x and 1.15x over 28 s and drift sideways (random
        // direction), plus a vertical drift on a different period (23 s) so the path never repeats exactly. All
        // animations reverse and run forever.
        void KenBurns(Image img)
        {
            var g = (TransformGroup)img.RenderTransform;
            var sc = (ScaleTransform)g.Children[0];
            var tr = (TranslateTransform)g.Children[1];
            var dir = rnd.Next(2) == 0 ? -1 : 1;
            var dur = TimeSpan.FromSeconds(28);
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            var zoom = new DoubleAnimation(1.05, 1.15, dur) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease };
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, zoom);
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, zoom);
            tr.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-28 * dir, 28 * dir, dur) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
            tr.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8, -10, TimeSpan.FromSeconds(23)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
        }

        /// <summary>The veins grow in from their corners.</summary>
        void Creep()
        {
            foreach (var v in new[] { veinsL, veinsR })
            {
                // Stops 1 and 2 of the mask are the edge of the wipe; sweeping them from the corner outwards (3.2 s) reveals the veins.
                var mask = (LinearGradientBrush)v.OpacityMask;
                if (!motion) { mask.GradientStops[1].Offset = 1; mask.GradientStops[2].Offset = 1.15; continue; }
                var t = TimeSpan.FromSeconds(3.2);
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                mask.GradientStops[1].BeginAnimation(GradientStop.OffsetProperty, new DoubleAnimation(-0.15, 1, t) { EasingFunction = ease });
                mask.GradientStops[2].BeginAnimation(GradientStop.OffsetProperty, new DoubleAnimation(0, 1.15, t) { EasingFunction = ease });
            }
        }

        /// <summary>"horror" (Blackthorn, the studio: smoke, veins, flicker) or "gold" (RNG Quest: warm light, rising glints).</summary>
        /// <remarks>The two themes cross-fade: each layer of the theme being left fades out while the other's fades in.</remarks>
        public void SetTheme(string name)
        {
            if (name == theme) return;
            theme = name;
            var gold = name == "gold";
            Ui.Animate(smokeBack, OpacityProperty, gold ? 0 : 0.30, 700);
            Ui.Animate(smokeFront, OpacityProperty, gold ? 0 : 0.42, 700);
            if (gold) { Ui.Animate(veinsL, OpacityProperty, 0, 600); Ui.Animate(veinsR, OpacityProperty, 0, 600); }
            Ui.Animate(warm, OpacityProperty, gold ? 1 : 0, 900);
            Ui.Animate(sparkles, OpacityProperty, gold ? 1 : 0, 900);
            if (gold) Sparkle(); else sparkles.Children.Clear();
        }

        /// <summary>Glints of gold drifting up through the light, twinkling as they go.</summary>
        void Sparkle()
        {
            sparkles.Children.Clear();
            if (!motion || ActualWidth < 10) return;
            var w = ActualWidth;
            var h = ActualHeight;
            // 46 glints. Each rises from below the bottom edge to somewhere in the top 15%, drifting sideways a little,
            // on its own 9-21 s loop. A negative BeginTime starts each one part-way through its loop, so they are
            // spread out from the first frame instead of all rising together.
            for (var i = 0; i < 46; i++)
            {
                var size = 2 + rnd.NextDouble() * 5;
                var dot = new System.Windows.Shapes.Ellipse
                {
                    Width = size * 3, Height = size * 3,
                    Fill = new RadialGradientBrush(Color.FromArgb(0xFF, 0xFF, 0xE3, 0x8A), Color.FromArgb(0x00, 0xFF, 0xC8, 0x40)),
                    Opacity = 0,
                };
                Canvas.SetLeft(dot, rnd.NextDouble() * w);
                sparkles.Children.Add(dot);
                var secs = 9 + rnd.NextDouble() * 12;
                var start = TimeSpan.FromSeconds(rnd.NextDouble() * secs);
                dot.BeginAnimation(Canvas.TopProperty, new DoubleAnimation(h + 20, h * 0.15 * rnd.NextDouble(), TimeSpan.FromSeconds(secs))
                                   { RepeatBehavior = RepeatBehavior.Forever, BeginTime = -start });
                dot.BeginAnimation(Canvas.LeftProperty, new DoubleAnimation(Canvas.GetLeft(dot), Canvas.GetLeft(dot) + (rnd.NextDouble() - 0.5) * 120, TimeSpan.FromSeconds(secs))
                                   { RepeatBehavior = RepeatBehavior.Forever, BeginTime = -start });
                // The twinkle: opacity goes up, dips, up again and out over the loop, with random peaks.
                var tw = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(secs), RepeatBehavior = RepeatBehavior.Forever, BeginTime = -start };
                tw.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
                tw.KeyFrames.Add(new LinearDoubleKeyFrame(0.9 * rnd.NextDouble() + 0.1, KeyTime.FromPercent(0.25)));
                tw.KeyFrames.Add(new LinearDoubleKeyFrame(0.2, KeyTime.FromPercent(0.5)));
                tw.KeyFrames.Add(new LinearDoubleKeyFrame(0.8 * rnd.NextDouble() + 0.1, KeyTime.FromPercent(0.7)));
                tw.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
                dot.BeginAnimation(OpacityProperty, tw);
            }
        }

        /// <summary>A muted gameplay loop over the picture (a local file or an https address); null stops it.</summary>
        public void ShowVideo(Uri uri)
        {
            if (uri == videoUri) return;   // already playing this one
            videoUri = uri;
            if (uri == null || !motion) { video.Stop(); video.Source = null; video.Opacity = 0; return; }
            video.Opacity = 0;
            video.Source = uri;
            video.Play();
        }

        // A quick 420 ms stutter of the picture's brightness, like a failing light (horror theme only). The steps are
        // discrete jumps (not eased) on purpose, so it looks like a flicker rather than a fade.
        void Flicker()
        {
            if (!motion || theme == "gold") return;
            var f = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(420) };
            f.KeyFrames.Add(new DiscreteDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.Zero)));
            f.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.78, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(60))));
            f.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.96, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(120))));
            f.KeyFrames.Add(new DiscreteDoubleKeyFrame(0.72, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(190))));
            f.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(420))));
            pictures.BeginAnimation(OpacityProperty, f);
        }

        /// <summary>
        /// Starts or stops everything that moves: smoke, vein pulse, picture drift, grain, flicker, sparkles and the video.
        /// Called when the backdrop loads and whenever "Reduce motion" is switched.
        /// </summary>
        public void SetMotion(bool on)
        {
            motion = on;
            // Smoke: slide each brush left by one tile width, forever (a null animation stops it where it is).
            foreach (var r in new[] { smokeBack, smokeFront })
            {
                var t = (TranslateTransform)((ImageBrush)r.Fill).Transform;
                if (on) t.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, -1280, TimeSpan.FromSeconds((double)r.Tag)) { RepeatBehavior = RepeatBehavior.Forever });
                else t.BeginAnimation(TranslateTransform.XProperty, null);
            }
            foreach (var v in new[] { veinsL, veinsR })
            {
                // a slow pulse, like something breathing
                var sc = new ScaleTransform(1, 1);
                v.RenderTransformOrigin = v.HorizontalAlignment == HorizontalAlignment.Left ? new Point(0, 1) : new Point(1, 0);
                v.RenderTransform = sc;
                if (on)
                {
                    var p = new DoubleAnimation(1, 1.035, TimeSpan.FromSeconds(3.4)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase() };
                    sc.BeginAnimation(ScaleTransform.ScaleXProperty, p);
                    sc.BeginAnimation(ScaleTransform.ScaleYProperty, p);
                }
            }
            foreach (var img in new[] { a, b })
            {
                if (on && img.Source != null) KenBurns(img);
                else if (!on)
                {
                    var g = (TransformGroup)img.RenderTransform;
                    ((ScaleTransform)g.Children[0]).BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    ((ScaleTransform)g.Children[0]).BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    ((TranslateTransform)g.Children[1]).BeginAnimation(TranslateTransform.XProperty, null);
                    ((TranslateTransform)g.Children[1]).BeginAnimation(TranslateTransform.YProperty, null);
                }
            }
            if (on) { grainTimer.Start(); flickerTimer.Start(); } else { grainTimer.Stop(); flickerTimer.Stop(); }
            if (theme == "gold") { if (on) Sparkle(); else sparkles.Children.Clear(); }
            if (!on) ShowVideo(null);
        }
    }
}
