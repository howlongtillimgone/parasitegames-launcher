// Music and UI sounds. Music uses WPF's MediaPlayer (mp3, fades), short UI sounds use SoundPlayer (wav). Files live in
// the "Audio" folder next to the exe. Everything here must run on the UI thread (MediaPlayer and the timer need it).
using System;
using System.Collections.Generic;
using System.IO;
using System.Media;
using System.Windows.Media;
using System.Windows.Threading;

namespace ParasiteGames.Launcher.Core
{
    /// <summary>
    /// The launcher's music and UI sounds. Each game's own music plays quietly on its pages (Blackthorn's title theme,
    /// RNG Quest's lobby), cross-fading between them; it pauses while a game runs or the launcher is hidden. UI sounds
    /// are short and soft (tools/make_sounds.py). Settings: music volume, UI sounds on/off, and the mute in the top bar.
    /// </summary>
    public static class Sound
    {
        static string Dir => Path.Combine(Paths.AppDir, "Audio");
        static MediaPlayer playing, fading;   // the track fading in (or holding), and the old one fading out
        static string track;                  // the name of the track that should be playing
        static readonly DispatcherTimer fader = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        static readonly Dictionary<string, SoundPlayer> ui = new Dictionary<string, SoundPlayer>();
        static double target;                   // the volume the fade is heading for (0 when muted or paused)
        public static bool Enabled = true;      // (off in the self-test)
        public static double Volume = 0.3;      // 0..1, the music
        /// <summary>The short click/hover sounds (Settings > Sound).</summary>
        public static bool UiSounds = true;
        /// <summary>The mute button in the top bar: silences music and UI sounds without losing the setting.</summary>
        public static bool Muted;
        static bool paused;   // a game is running or the window is hidden

        static Sound()
        {
            fader.Tick += (s, e) => Step();
        }

        /// <summary>Plays a game's music ("blackthorn", "rngquest"), or fades it out (null).</summary>
        public static void Music(string name)
        {
            if (!Enabled || name == track) return;
            track = name;
            if (fading != null) { fading.Stop(); fading.Close(); }
            fading = playing;
            playing = null;
            var file = name == null ? null : Path.Combine(Dir, $"music_{name}.mp3");
            if (file != null && File.Exists(file))
            {
                var p = new MediaPlayer { Volume = 0 };
                // MediaPlayer has no loop switch, so restart at the end. It starts silent and the fader brings it up (see Step).
                p.MediaEnded += (s, e) => { p.Position = TimeSpan.Zero; p.Play(); };   // (the themes are made to loop)
                p.MediaFailed += (s, e) => { Problem = $"{name}: {e.ErrorException?.Message}"; Log.Write("music " + Problem); };
                p.Open(new Uri(file));
                if (!paused && !Muted) p.Play();
                playing = p;
            }
            Retarget();
        }

        // Sets the fade's goal volume and (re)starts the timer that moves towards it. The page's music steps aside while a
        // soundtrack track is playing (Listen).
        static void Retarget()
        {
            target = Muted || paused || listen != null ? 0 : Volume;
            if (listen != null) listen.Volume = Muted ? 0 : ListenVolume;
            fader.Start();
        }

        // ---- the soundtrack (1.8): one track at a time, streamed from the website, louder than the page music ----
        static MediaPlayer listen;
        static double ListenVolume => Math.Max(0.35, Math.Min(1, Volume * 2));
        /// <summary>The soundtrack track playing now (its file name), or null.</summary>
        public static string Listening { get; private set; }
        /// <summary>A track started or stopped (the page redraws its play buttons).</summary>
        public static event Action ListenChanged;
        /// <summary>How far into the playing track, and how long it is (zero until it has opened).</summary>
        public static TimeSpan ListenPosition => listen?.Position ?? TimeSpan.Zero;
        public static TimeSpan ListenLength => listen != null && listen.NaturalDuration.HasTimeSpan ? listen.NaturalDuration.TimeSpan : TimeSpan.Zero;

        /// <summary>Plays one soundtrack track (stopping any other); the page's music fades out until it ends or is stopped.</summary>
        public static void Listen(string file, Uri url)
        {
            StopListening(quiet: true);
            listen = new MediaPlayer { Volume = Muted ? 0 : ListenVolume };
            var p = listen;
            p.MediaEnded += (s, e) => { if (listen == p) StopListening(); };
            p.MediaFailed += (s, e) => { Problem = $"{file}: {e.ErrorException?.Message}"; Log.Write("soundtrack " + Problem); if (listen == p) StopListening(); };
            p.Open(url);
            if (!paused) p.Play();
            Listening = file;
            Retarget();
            ListenChanged?.Invoke();
        }

        /// <summary>Stops the soundtrack track, if one is playing; the page's music comes back.</summary>
        public static void StopListening(bool quiet = false)
        {
            if (listen == null) return;
            listen.Stop();
            listen.Close();
            listen = null;
            Listening = null;
            if (quiet) return;
            Retarget();
            ListenChanged?.Invoke();
        }

        // One tick of the fade (every 50 ms, 0.02 volume per tick: a full fade takes about 2.5 s). The new track rises to the target while
        // the old one falls to 0 and is released. The timer stops itself once nothing is moving. A paused or muted track is
        // paused (not stopped) when it reaches silence, so it carries on from the same spot.
        static void Step()
        {
            var done = true;
            if (playing != null)
            {
                var v = playing.Volume + Math.Sign(target - playing.Volume) * 0.02;
                if (Math.Abs(target - playing.Volume) <= 0.02) v = target; else done = false;
                playing.Volume = v;
                if (v > 0 && target > 0) playing.Play();
                if (v == 0 && target == 0) playing.Pause();
            }
            if (fading != null)
            {
                fading.Volume = Math.Max(0, fading.Volume - 0.02);
                if (fading.Volume <= 0) { fading.Stop(); fading.Close(); fading = null; } else done = false;
            }
            if (done) fader.Stop();
        }

        /// <summary>Quiet while a game runs or the launcher is hidden.</summary>
        public static void Pause(bool on)
        {
            if (paused == on) return;
            paused = on;
            if (listen != null) { if (on) listen.Pause(); else listen.Play(); }
            Retarget();
        }

        /// <summary>Mutes or unmutes with a fade.</summary>
        public static void SetMuted(bool on)
        {
            Muted = on;
            Retarget();
        }

        /// <summary>Sets the music volume (clamped to 0..1) and fades to it.</summary>
        public static void SetVolume(double v)
        {
            Volume = Math.Max(0, Math.Min(1, v));
            Retarget();
        }

        // ---- for the self-test (it plays the music at volume 0, so nothing is heard) ----
        /// <summary>The track that should be playing, or null.</summary>
        public static string Track => track;
        /// <summary>The last music error (a file that wouldn't open), for the self-test to report.</summary>
        public static string Problem;
        /// <summary>The current track opened and its length is known, i.e. the mp3 is really readable.</summary>
        public static bool TrackLoaded => playing != null && playing.NaturalDuration.HasTimeSpan;

        /// <summary>Loads every UI sound without playing it: null if they're all there and readable, else what's wrong.</summary>
        public static string CheckFiles()
        {
            var bad = new List<string>();
            foreach (var n in new[] { "hover", "click", "page", "done", "wrong" })
            {
                try { using (var p = new SoundPlayer(Path.Combine(Dir, $"ui_{n}.wav"))) p.Load(); }
                catch (Exception e) { bad.Add($"{n}: {e.Message}"); }
            }
            foreach (var m in new[] { "blackthorn", "rngquest" })
                if (!File.Exists(Path.Combine(Dir, $"music_{m}.mp3"))) bad.Add($"music_{m}.mp3 missing");
            return bad.Count == 0 ? null : string.Join("; ", bad);
        }

        /// <summary>A UI sound: hover, click, page, done, wrong.</summary>
        public static void Play(string name)
        {
            if (!Enabled || !UiSounds || Muted || paused) return;
            try
            {
                // Each sound is loaded once and kept; Load() reads it fully so the first play has no delay.
                if (!ui.TryGetValue(name, out var p))
                {
                    var file = Path.Combine(Dir, $"ui_{name}.wav");
                    if (!File.Exists(file)) return;
                    p = new SoundPlayer(file);
                    p.Load();
                    ui[name] = p;
                }
                p.Play();
            }
            catch (Exception e) { Log.Error("sound " + name, e); }
        }
    }
}
