using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using ParasiteGames.Launcher.Core;

// Backdrop.cs: the picture that sits behind every page (one Backdrop in the main window; pages only tell it what to
// show through Show / SetTheme / ShowVideo). It is a stack of layers in one Grid. From the back:
//   1. two pictures (a and b) that cross-fade, each with a slow zoom-and-drift (Ken Burns)
//   2. an optional muted gameplay video
//   3. a dimming layer and two dark gradients (left and bottom) that keep the words readable
//   4. the theme's own touch: a warm glow from below (RNG Quest), or smoke and creeping veins (Blackthorn's own screens only)
//   5. a soft vignette.
// 1.8 (the website's calm look): no film grain, no flicker, no sparkles; smoke and veins only where a page asks for them
// (Page.Veins), the way the website keeps them for the Blackthorn hero. Everything that moves checks "motion"
// (Settings > Reduce motion) and stands still when it is off.
namespace ParasiteGames.Launcher.UI
{
    /// <summary>
    /// The picture behind every page: the art drifts and slowly zooms (Ken Burns) under a dark wash that keeps the cards
    /// readable. On Blackthorn's own screens smoke rolls along the floor and red veins creep in from the corners. Reduce
    /// motion (Settings) stills everything.
    /// </summary>
    public class Backdrop : Grid
    {
        // The two pictures take turns: the new one fades in on top of the old one, then they swap roles.
        readonly Grid pictures = new Grid();
        readonly Image a = Pic(), b = Pic();
        bool aFront = true;   // which of a / b is the one on top now
        readonly Rectangle dim = new Rectangle { Fill = Ui.B(Ui.Ink), Opacity = 0.3 };   // its opacity is the page's "darkness"
        readonly Rectangle smokeBack, smokeFront;
        readonly Image veinsL, veinsR;
        readonly Random rnd = new Random();
        bool motion = true;
        ImageSource current;      // the picture showing now (so asking for the same one again does nothing)
        string theme = "horror";  // "horror" or "gold"
        double strength;          // the page's smoke-and-veins strength (Page.Veins), 0 = none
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

        /// <summary>Builds all the layers (in drawing order, back to front). Nothing moves until <see cref="SetMotion"/> runs on Loaded.</summary>
        public Backdrop()
        {
            // Clip so the zoomed, drifting pictures never spill over the top bar.
            ClipToBounds = true;
            Background = Ui.B(Ui.Ink);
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
            // RNG Quest's theme: a soft warm light from below
            warm.Fill = new RadialGradientBrush(new GradientStopCollection
            {
                new GradientStop(Color.FromArgb(0x40, 0xE8, 0xA8, 0x30), 0), new GradientStop(Color.FromArgb(0x00, 0xE8, 0xA8, 0x30), 1),
            }) { Center = new Point(0.7, 1.0), GradientOrigin = new Point(0.7, 1.0), RadiusX = 0.8, RadiusY = 0.7 };
            Children.Add(warm);
            // darker to the left (where the words are) and at the bottom, in the page's ink (11, 8, 9)
            Children.Add(new Rectangle
            {
                Fill = new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0xEE, 11, 8, 9), 0), new GradientStop(Color.FromArgb(0xA8, 11, 8, 9), 0.38),
                    new GradientStop(Color.FromArgb(0x26, 11, 8, 9), 0.78), new GradientStop(Color.FromArgb(0x10, 11, 8, 9), 1),
                }, 0),
            });
            Children.Add(new Rectangle
            {
                Fill = new LinearGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0xB0, 11, 8, 9), 0), new GradientStop(Color.FromArgb(0x00, 11, 8, 9), 0.18),
                    new GradientStop(Color.FromArgb(0x00, 11, 8, 9), 0.42), new GradientStop(Color.FromArgb(0xF4, 11, 8, 9), 1),
                }, 90),
            });
            // Two smoke layers crossing at different speeds (70 s and 46 s per loop) give a bit of depth. Hidden until a page asks.
            smokeBack = Smoke("smoke_back.png", 70);
            smokeFront = Smoke("smoke_front.png", 46);
            Children.Add(smokeBack);
            Children.Add(smokeFront);
            // Veins from the bottom-left and top-right corners, pushed partly off-screen by negative margins.
            veinsL = Veins("veins_left.png", HorizontalAlignment.Left, VerticalAlignment.Bottom, new Thickness(-150, 0, 0, -120));
            veinsR = Veins("veins_right.png", HorizontalAlignment.Right, VerticalAlignment.Top, new Thickness(0, -170, -170, 0));
            Children.Add(veinsL);
            Children.Add(veinsR);
            // A soft vignette: clear in the middle, a little darker at the edges.
            Children.Add(new Rectangle
            {
                IsHitTestVisible = false,
                Fill = new RadialGradientBrush(new GradientStopCollection
                {
                    new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.6), new GradientStop(Color.FromArgb(0x90, 0, 0, 0), 1.0),
                }) { RadiusX = 0.75, RadiusY = 0.85 },
            });
            // Start the moving parts when the window shows the backdrop.
            Loaded += (s, e) => SetMotion(Ui.Motion);
        }

        // A strip of tiling smoke along the bottom (520 px tall). SetMotion slides its brush sideways by one tile width
        // (1280 px) per loop, which tiles seamlessly. The loop time rides along in Tag until SetMotion reads it.
        Rectangle Smoke(string file, double seconds)
        {
            var brush = new ImageBrush(Images.Bundled(file))
            {
                TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 1280, 520), ViewportUnits = BrushMappingMode.Absolute,
                Stretch = Stretch.Fill, AlignmentY = AlignmentY.Bottom, Transform = new TranslateTransform(),
            };
            var r = new Rectangle { Fill = brush, Height = 520, VerticalAlignment = VerticalAlignment.Bottom, Opacity = 0, IsHitTestVisible = false };
            r.Tag = seconds;
            return r;
        }

        // One corner of veins. The opacity mask is a soft-edged wipe from the corner outwards: Creep() moves its stops
        // to make the veins grow in. The mask's direction depends on which side the picture is on.
        static Image Veins(string file, HorizontalAlignment h, VerticalAlignment v, Thickness m) => new Image
        {
            Source = Images.Bundled(file), Width = 780, Height = 780, HorizontalAlignment = h, VerticalAlignment = v, Margin = m,
            Opacity = 0, IsHitTestVisible = false,
            OpacityMask = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Colors.White, 0), new GradientStop(Colors.White, 1), new GradientStop(Colors.Transparent, 1.15),
            }, h == HorizontalAlignment.Left ? new Point(0, 1) : new Point(1, 0), h == HorizontalAlignment.Left ? new Point(1, 0) : new Point(0, 1)),
        };

        /// <summary>Shows a picture (cross-fading from the last one), how dark the page wants it, and how much smoke and veins.</summary>
        /// <param name="src">The picture. Null keeps the current one, and the same picture again is ignored (no restart of the animation).</param>
        /// <param name="darkness">The dimming layer's opacity, 0 to 1.</param>
        /// <param name="veins">Smoke and veins, 0 (none: most pages) to 1 (horror theme only; the gold theme never has them).</param>
        public void Show(ImageSource src, double darkness, double veins = 0)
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
            // Darkness, smoke and veins ease to the page's values, so changing page never pops.
            Ui.Animate(dim, OpacityProperty, darkness, 500);
            strength = veins;
            Atmosphere(800);
        }

        // Fades smoke and veins to the current page's strength (none in the gold theme).
        void Atmosphere(int ms)
        {
            var k = theme == "gold" ? 0 : Math.Max(0, Math.Min(1, strength));
            Ui.Animate(smokeBack, OpacityProperty, 0.5 * k, ms);
            Ui.Animate(smokeFront, OpacityProperty, 0.7 * k, ms);
            Ui.Animate(veinsL, OpacityProperty, 0.65 * k, ms);
            Ui.Animate(veinsR, OpacityProperty, 0.55 * k, ms);
        }

        // The slow "Ken Burns" move on a picture: zoom between 1.05x and 1.12x over 30 s and drift sideways (random
        // direction), plus a vertical drift on a different period (23 s) so the path never repeats exactly. All
        // animations reverse and run forever.
        void KenBurns(Image img)
        {
            var g = (TransformGroup)img.RenderTransform;
            var sc = (ScaleTransform)g.Children[0];
            var tr = (TranslateTransform)g.Children[1];
            var dir = rnd.Next(2) == 0 ? -1 : 1;
            var dur = TimeSpan.FromSeconds(30);
            var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
            var zoom = new DoubleAnimation(1.05, 1.12, dur) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease };
            sc.BeginAnimation(ScaleTransform.ScaleXProperty, zoom);
            sc.BeginAnimation(ScaleTransform.ScaleYProperty, zoom);
            tr.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-24 * dir, 24 * dir, dur) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = ease });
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

        /// <summary>"horror" (Blackthorn, the studio) or "gold" (RNG Quest: a warm light from below, no smoke or veins).</summary>
        /// <remarks>The two themes cross-fade: each layer of the theme being left fades out while the other's fades in.</remarks>
        public void SetTheme(string name)
        {
            if (name == theme) return;
            theme = name;
            Ui.Animate(warm, OpacityProperty, name == "gold" ? 1 : 0, 900);
            Atmosphere(700);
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

        /// <summary>
        /// Starts or stops everything that moves: smoke, vein pulse, picture drift and the video.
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
            if (!on) ShowVideo(null);
        }
    }
}
