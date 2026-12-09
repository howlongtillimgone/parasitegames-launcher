"""Makes the key pair for launch tickets (launcher 1.4: a Blackthorn test build starts only with a ticket the bot signed).

    python tools/make_ticket_key.py          makes the pair if there isn't one yet (else just rewrites LaunchKey.cs)
    python tools/make_ticket_key.py --new    a NEW pair: every test build made with the old one stops starting until
                                             it's rebuilt, and the bot must be sent the new .env (deploy\\push.ps1)

The private half goes into the bot's .env as LAUNCHER_TICKET_KEY: only the bot reads it, and push.ps1 takes .env to the
server with the rest. The public half goes into the game as BlackthornUnity/Assets/Scripts/LaunchKey.cs. It never
prints the private key. RSA-2048 made with Python's own `secrets` (no extra packages), checked before it's saved."""
import base64
import hashlib
import json
import math
import secrets
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
BOT_ENV = ROOT.parent / "BlackthornUnity" / "Tools" / "discord" / "bot" / ".env"
GAME_KEY = ROOT.parent / "BlackthornUnity" / "Assets" / "Scripts" / "LaunchKey.cs"
NAME = "LAUNCHER_TICKET_KEY"
E = 65537
SMALL = [p for p in range(3, 3000, 2) if all(p % q for q in range(3, int(p ** 0.5) + 1, 2))]


def probable_prime(n, rounds=48):
    for p in SMALL:
        if n % p == 0:
            return n == p
    d, r = n - 1, 0
    while d % 2 == 0:
        d //= 2
        r += 1
    for _ in range(rounds):   # Miller-Rabin with random bases
        x = pow(secrets.randbelow(n - 3) + 2, d, n)
        if x in (1, n - 1):
            continue
        for _ in range(r - 1):
            x = pow(x, 2, n)
            if x == n - 1:
                break
        else:
            return False
    return True


def prime(bits):
    while True:
        c = secrets.randbits(bits) | (3 << (bits - 2)) | 1   # the top two bits set, so p*q has all 2*bits bits
        if math.gcd(c - 1, E) == 1 and probable_prime(c):
            return c


def make_pair():
    while True:
        p, q = prime(1024), prime(1024)
        n = p * q
        if p != q and n.bit_length() == 2048:
            d = pow(E, -1, (p - 1) * (q - 1))
            return n, d


def check(n, d):
    """Sign and verify a test message the way the bot and the game do."""
    k = (n.bit_length() + 7) // 8
    t = bytes.fromhex("3031300d060960864801650304020105000420") + hashlib.sha256(b"ParasiteGames ticket check").digest()
    em = b"\x00\x01" + b"\xff" * (k - len(t) - 3) + b"\x00" + t
    s = pow(int.from_bytes(em, "big"), d, n)
    return pow(s, E, n).to_bytes(k, "big") == em


def read_env():
    if not BOT_ENV.exists():
        return [], None
    lines = BOT_ENV.read_text(encoding="utf-8").splitlines()
    for line in lines:
        if line.strip().startswith(NAME + "="):
            v = line.split("=", 1)[1].strip()
            if v:
                d = json.loads(base64.b64decode(v))
                return lines, (int(d["n"], 16), int(d["d"], 16))
    return lines, None


def write_env(lines, n, d):
    value = base64.b64encode(json.dumps({"n": format(n, "x"), "d": format(d, "x"), "e": E}).encode()).decode()
    note = "# The launch tickets' signing key (tools/make_ticket_key.py in the launcher's folder). Secret: never share it."
    out = [l for l in lines if not l.strip().startswith(NAME + "=") and l.strip() != note]
    while out and not out[-1].strip():
        out.pop()
    out += ["", note, f"{NAME}={value}"]
    BOT_ENV.write_text("\n".join(out) + "\n", encoding="utf-8")


def write_game_key(n):
    modulus = base64.b64encode(n.to_bytes(256, "big")).decode()
    exponent = base64.b64encode(E.to_bytes(3, "big")).decode()
    fp = hashlib.sha256(n.to_bytes(256, "big")).hexdigest()[:16]
    GAME_KEY.write_text(f"""namespace Blackthorn
{{
    /// <summary>The public half of the launch tickets' key (LaunchTicket.cs checks tickets with it). Made by the launcher's
    /// tools/make_ticket_key.py, which put the private half in the bot's .env. Public: it can check a ticket, not make one.
    /// Key {fp}.</summary>
    public static class LaunchKey
    {{
        public const string Modulus = "{modulus}";
        public const string Exponent = "{exponent}";
        public const string Fingerprint = "{fp}";
    }}
}}
""", encoding="utf-8")
    return fp


def main():
    lines, have = read_env()
    if have and "--new" not in sys.argv:
        n, d = have
        print("the bot's .env already has a ticket key: kept it")
    else:
        print("making a new RSA-2048 key pair (a few seconds)...")
        n, d = make_pair()
        if not check(n, d):
            raise SystemExit("the new key failed its check: nothing was saved")
        write_env(lines, n, d)
        print(f"private half saved in {BOT_ENV} as {NAME} (not shown)")
    if not check(n, d):
        raise SystemExit("the key in .env failed its check")
    fp = write_game_key(n)
    print(f"public half written to {GAME_KEY} (key {fp})")


if __name__ == "__main__":
    main()
