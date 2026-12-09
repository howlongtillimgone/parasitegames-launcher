"""Copies Blackthorn's achievement list into the launcher (src/achievements.blackthorn.json) for the profile page, and
into the bot (achievements_blackthorn.json) for /achievements and the website.

Run it after changing BlackthornUnity/Assets/Resources/Data/Achievements.json, then rebuild the launcher and deploy the bot. Only what
the page shows is copied: id, name, description, the hint a secret one shows instead, and its Gamerscore.

    python tools/sync_achievements.py
"""
import json
import pathlib

HERE = pathlib.Path(__file__).resolve().parent.parent
GAME = HERE.parent / "BlackthornUnity" / "Assets" / "Resources" / "Data" / "Achievements.json"
OUT = HERE / "src" / "achievements.blackthorn.json"
BOT = HERE.parent / "BlackthornUnity" / "Tools" / "discord" / "bot" / "achievements_blackthorn.json"   # (the bot's copy: launcher_achievements.py)


def main():
    src = json.loads(GAME.read_text(encoding="utf-8"))
    out = []
    for a in src["List"]:
        out.append({"id": a["id"], "name": a["name"], "description": a.get("description", ""),
                    "secret": bool(a.get("secret")), "hint": a.get("hidden") or "", "gamerscore": int(a.get("gamerscore", 0))})
    text = json.dumps({"game": "blackthorn", "list": out}, indent=1, ensure_ascii=False) + "\n"
    OUT.write_text(text, encoding="utf-8")
    BOT.write_text(text, encoding="utf-8")
    print(f"{len(out)} achievements, {sum(a['gamerscore'] for a in out)} Gamerscore -> {OUT} and {BOT}")


if __name__ == "__main__":
    main()
