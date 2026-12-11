using System;

// Studio.cs (1.8): the studio's own words and pictures that the launcher shows beside the live data: Blackthorn's features,
// chapters, soundtrack and questions (its game page's tabs, the same as on the website's Blackthorn page), and the
// coming-soon cards (Library). Kept in one place so the website and the launcher say the same thing: when the website's
// Blackthorn page or "More from the studio" changes, change it here too. Pictures are bundled (Assets\show_*.jpg,
// made by tools\make_assets.py from the website's); the soundtrack streams from the website.
namespace ParasiteGames.Launcher.UI
{
    /// <summary>The studio's showcase content: Blackthorn's features, chapters, soundtrack and FAQ, and what's coming.</summary>
    public static class Studio
    {
        /// <summary>One thing you do in Blackthorn: a title, a line about it and its picture (a bundled asset).</summary>
        public class Feature { public string Title, Text, Picture; }

        /// <summary>A chapter: its number in words, its name, a line, its picture; Soon marks one that isn't out yet (and says when).</summary>
        public class Chapter { public string Label, Title, Text, Picture, Soon; }

        /// <summary>A soundtrack track: its name, where it plays in the game, and its file on the website.</summary>
        public class Track { public string Title, Text, File; public Uri Url => new Uri(Ui.Site + "/assets/music/" + File); }

        /// <summary>A question and its answer.</summary>
        public class Question { public string Q, A; }

        /// <summary>A coming-soon card: a tag in its colour, a title, a line, its picture, and where a click goes (a game tab or a web page).</summary>
        public class Coming { public string Tag, TagColour, Title, Text, Picture, Game, Tab, Url; }

        /// <summary>What you'll do in Blackthorn (the full game for PC and Xbox), as on the website.</summary>
        public static readonly Feature[] Features =
        {
            new Feature { Title = "Read everything", Text = "Notes, tapes and records hold the codes for locked doors and the truth about Ward C.", Picture = "show_bt_note.jpg" },
            new Feature { Title = "Hide. Hold your breath.", Text = "Lockers, beds and corners. When it's close, it can hear you breathe.", Picture = "show_bt_dorm.jpg" },
            new Feature { Title = "The case board", Text = "Pin every piece of evidence you find, and watch the story come together.", Picture = "show_bt_records.jpg" },
            new Feature { Title = "Find your way", Text = "A map of the hospital, goals that say what's next, and hints when you're stuck.", Picture = "show_bt_east_wing.jpg" },
            new Feature { Title = "Hardcore, if you dare", Text = "It sees and hears further, moves faster and comes back sooner, and you can't hold your breath as long.", Picture = "show_bt_stair_torch.jpg" },
            new Feature { Title = "17 achievements", Text = "Some of them secret until you earn them, plus records of your best times.", Picture = "show_bt_reception.jpg" },
            new Feature { Title = "Controller or keyboard", Text = "Full controller support on PC and Xbox, every key and button remappable, and vibration you can feel.", Picture = "show_bt_lobby.jpg" },
            new Feature { Title = "Play your way", Text = "Subtitles, text size, reduced flashing, less camera shake and head bob, and a margin for TVs. Story difficulty is gentler.", Picture = "show_bt_stair_lights.jpg" },
            new Feature { Title = "Extras", Text = "Achievements, records, a gallery, the soundtrack and the credits, all in the menu.", Picture = "show_bt_plant.jpg" },
        };

        /// <summary>Blackthorn's chapters: three out, the fourth coming.</summary>
        public static readonly Chapter[] Chapters =
        {
            new Chapter { Label = "Chapter One", Title = "The Arrival", Text = "The access road, the gatehouse and the dark lobby. Bring the power back on.", Picture = "show_bt_gatehouse.jpg" },
            new Chapter { Label = "Chapter Two", Title = "The Forgotten Ward", Text = "Ward C. Your mother worked here. Somebody still does.", Picture = "show_bt_ch2a.jpg" },
            new Chapter { Label = "Chapter Three", Title = "Beneath Blackthorn", Text = "Some floors aren't on the plans.", Picture = "show_bt_ch3a.jpg" },
            new Chapter { Label = "Chapter Four", Title = "The Last Patient", Text = "The story goes on, further down.", Picture = "show_bt_lower.jpg", Soon = "Early 2027" },
        };

        /// <summary>Blackthorn's soundtrack, straight from the game (the website's Watch &amp; listen page has the same six).</summary>
        public static readonly Track[] Tracks =
        {
            new Track { Title = "Blackthorn", Text = "The main menu. Sparse piano over a drone.", File = "blackthorn_menu_theme.mp3" },
            new Track { Title = "The Package", Text = "The prologue: a cassette in her handwriting.", File = "blackthorn_intro.mp3" },
            new Track { Title = "Maintenance", Text = "Chapter one: footsteps in the basement.", File = "blackthorn_basement.mp3" },
            new Track { Title = "Ward C", Text = "Chapter two: the corridor that keeps coming back.", File = "blackthorn_loop.mp3" },
            new Track { Title = "The Dark", Text = "Chapter two: when the lights go.", File = "blackthorn_thedark.mp3" },
            new Track { Title = "Lower Level", Text = "The lift going down.", File = "blackthorn_ending.mp3" },
        };

        /// <summary>Good to know about Blackthorn, as on the website.</summary>
        public static readonly Question[] Faq =
        {
            new Question { Q = "Where can I play Blackthorn?", A = "The free preview, with all three chapters, is on Roblox for computers, phones, tablets and consoles. The full game for Windows PC and Xbox is in closed testing: testers play it here, in the launcher." },
            new Question { Q = "How do I become a tester?", A = "Apply in our Discord. Windows testers need a PC that runs Windows 10 or 11 and can handle a modern 3D game; Xbox testers need an Xbox One or Series console in Developer Mode." },
            new Question { Q = "Does it cost anything?", A = "No. The Roblox preview is free, and so are the test builds and the launcher." },
            new Question { Q = "How scary is it?", A = "It's a psychological horror game, with disturbing themes, jump scares and flashing lights. A photosensitivity warning shows before it starts, the flashing can be reduced, and Story difficulty is gentler." },
            new Question { Q = "When does the full game come out?", A = "Chapter Four, The Last Patient, is planned for early 2027 and the full release for later in 2027. Dates move when testing finds something that needs more work; the roadmap (Community) always has the latest." },
        };

        /// <summary>A part of the story so far: the save's chapter id (null for the prologue), its label and title, and its paragraphs
        /// (Discord-style: **bold**).</summary>
        public class StoryPart { public string Id, Label, Title; public string[] Text; }

        /// <summary>The story so far, as on the website's story page: the prologue for everyone, each chapter once it's played.</summary>
        public static readonly StoryPart[] Story =
        {
            new StoryPart { Label = "Prologue", Title = "The package", Text = new[]
            {
                "A package arrives with no return address. Inside is a cassette, labelled in handwriting you know: your mother's. Iris Calloway worked as a nurse at Blackthorn Asylum, the hospital that closed after a fire in October 1987. Everyone said she died there.",
                "Her voice on the tape asks you to come. And it warns you: whatever calls you by your name in there, it isn't her.",
            } },
            new StoryPart { Id = "chapter1", Label = "Chapter One", Title = "The Arrival", Text = new[]
            {
                "You drive out to Blackthorn at night. No signal. The gate is chained, with a padlock that's far too new: someone has been here. In the gatehouse, the guard's log has one strange line from the night it closed: at 23:52 Iris asked whether \"the buses\" had come, then went back upstairs.",
                "Inside the main building there's no soot and no fire damage. The fire was a lie. Every clock is stopped at **3:17**. The superintendent's portrait, Dr Harrow, has its face scratched out. The visitor notice has rules, and two of them stay with you: Ward C may not receive visitors, and if a patient calls you by a name that isn't your own, don't correct them. Walk away.",
                "Then the register: Iris signed in at 03:17. Tonight.",
            } },
            new StoryPart { Id = "chapter2", Label = "Chapter Two", Title = "The Forgotten Ward", Text = new[]
            {
                "Ward C was due to be \"transferred\" at 04:00 on 15 October 1987. The roster stamps every patient TRANSFERRED, but the destination column is blank. Nobody left.",
                "Harrow's patients all had the same dream: a room under the hospital, a long table, and someone waiting at the end of it. He kept them sedated and listened, night after night, with the tape recorder running.",
                "Iris hid the real Ward C files in her locker, and one of them is yours. You were here once, as a patient. She got you out before the buses, then went back for the others. That's why she never let you inside.",
                "Things in the ward start calling you \"Nurse Calloway\". The notice was right: don't answer. At the end of the ward, a bed lift goes down to a floor that isn't on any plan: **LOWER LEVEL**.",
            } },
            new StoryPart { Id = "chapter3", Label = "Chapter Three", Title = "Beneath Blackthorn", Text = new[]
            {
                "The lift dies behind you. There's no way back up.",
                "Harrow's own transfer ledger fills in the blank column: every Ward C patient, LOWER LEVEL, **03:17**. The buses were a story for the staff. He recorded his sessions because each patient dreamed a different part of the way down: one had the tunnel, one had the stair, one had the names. He was collecting directions.",
                "The maintenance man's log explains the rest: Harrow wanted the boilers cold by three, and the door to the lower stair runs on the steam main. No steam, no way out. That's how the patients were sealed in at 03:17. And \"Is it four yet?\" was never about the time. It meant the fourth landing of the stair.",
                "At 03:16 Iris recorded over the end of Harrow's master reel: \"If you can hear this, you've come down too far.\" You hear her, but you never find her. And something down here wears her voice. The real Iris never calls you anything; the other one always does.",
                "Beyond the visiting room, the visitors' book has one last entry, in tonight's date: CALLOWAY, visitor, to be introduced.",
            } },
        };

        /// <summary>What's coming from the studio (the website's "More from the studio").</summary>
        public static readonly Coming[] Soon =
        {
            new Coming { Tag = "Blackthorn · Chapter Four", TagColour = Ui.RedHi, Title = "The Last Patient", Text = "The story goes further below Blackthorn. Coming early 2027.",
                         Picture = "show_bt_lower.jpg", Game = "blackthorn", Tab = "chapters" },
            new Coming { Tag = "Being rebuilt · Spring 2027", TagColour = Ui.GoldHi, Title = "RNG Quest", Text = "Rebuilt from scratch with all-original models, pets, weapons and effects. The original is still free to play.",
                         Picture = "show_rq_monsters.jpg", Url = Ui.Site + "/devlog/rebuilding-rng-quest/" },
            new Coming { Tag = "New game · Roblox", TagColour = Ui.Neutral, Title = "PATHOGEN", Text = "Design a pathogen, choose where it starts, and evolve it to infect the world before the cure.",
                         Picture = "show_pg_pill.jpg", Url = Ui.Site + "/portfolio/#pathogen" },
        };
    }
}
