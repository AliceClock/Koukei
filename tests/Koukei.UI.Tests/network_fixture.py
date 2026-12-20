"""Run the real isolated WinUI player against silent, generated loopback media.

python network_fixture.py --ffmpeg ffmpeg -- -Theme Dark -NoBuild
"""
import argparse
import collections
import http.server
import os
from pathlib import Path
import subprocess
import shutil
import ssl
import tempfile
import threading
import time
import urllib.parse

parser = argparse.ArgumentParser()
parser.add_argument("--ffmpeg", default="ffmpeg")
options, args = parser.parse_known_args()
if args[:1] == ["--"]:
    args = args[1:]
visits = collections.Counter()
ranges = []
rejected = []
start = None
live_edge = []
outage = None


class Stream(http.server.BaseHTTPRequestHandler):
    def handle(self):
        try:
            super().handle()
        except ssl.SSLError as error:
            if error.reason not in ("SSLV3_ALERT_CERTIFICATE_UNKNOWN", "TLSV1_ALERT_UNKNOWN_CA"):
                raise

    def log_message(self, *_):
        pass

    def do_GET(self):
        global start, outage
        name = urllib.parse.urlparse(self.path).path[1:]
        required = {"X-Koukei": "red,blue", "X-Test": "yes",
                    "User-Agent": "KoukeiTest", "Referer": origin + "/player"}
        missing = [k for k, v in required.items() if self.headers.get(k) != v]
        if missing:
            rejected.append((name, missing))
            self.send_error(403)
            return
        visits[name] += 1
        count = visits[name]
        if name == "wait":
            time.sleep(10)
            return
        if name == "forbidden.mp4":
            self.send_error(403)
            return
        if name in ("denied", "expired", "gone"):
            self.send_error({"denied": 401, "expired": 403, "gone": 410}[name])
            return
        if name == "restart.mp4":
            if count == 1:
                outage = time.monotonic()
            elif time.monotonic() - outage < 12:
                self.send_error(503)
                return
        if name == "stall.mp4" and count == 1:
            time.sleep(10)
            return
        if name == "retry.mp4" and count == 1:
            self.send_error(503)
            return
        if name == "radio":
            self.send_response(200)
            self.send_header("Content-Type", "audio/mpeg")
            self.end_headers()
            try:
                # Close the first connection cleanly without a Content-Length.
                for i in range(0, 32768 if count == 1 else len(media["music.mp3"]), 16384):
                    self.wfile.write(media["music.mp3"][i:i+16384])
                    time.sleep(.15)
            except OSError:
                pass
            return
        if name == "live.m3u8":
            if start is None:
                start = time.monotonic()
            seq = int(time.monotonic() - start) // 2
            if not live_edge or live_edge[-1][1] is not None:
                live_edge.append([seq, None])
            # A moving, finite window without ENDLIST.
            data = ("#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:2\n"
                    f"#EXT-X-MEDIA-SEQUENCE:{seq}\n" +
                    "".join(f"#EXTINF:2.000,\npart{i % 16}.ts\n" for i in range(seq, seq + 5))).encode()
        else:
            if live_edge and live_edge[-1][1] is None and name.endswith(".ts"):
                live_edge[-1][1] = int(name[4:-3])
            alias = {"opaque": "music.mp3", "video": "movie.mp4", "restart.mp4": "movie.mp4",
                     "retry.mp4": "movie.mp4", "stall.mp4": "movie.mp4", "slow.mp4": "movie.mp4"}
            data = media.get(alias.get(name, name))
        if not data:
            self.send_error(404)
            return
        request_range = self.headers.get("Range")
        pos = int(request_range[6:].split("-")[0]) if request_range else 0
        if name == "retry.mp4":
            ranges.append(pos)
        if name == "restart.mp4" and count == 1:
            # A premature clean EOF with no native HTTP length mismatch.
            data = data[:1450000]
        if pos >= len(data):
            self.send_error(416)
            return
        mime = {".m3u8": "application/vnd.apple.mpegurl", ".ts": "video/mp2t",
                ".mp4": "video/mp4", ".mp3": "audio/mpeg", ".mpd": "application/dash+xml",
                ".m4s": "video/mp4", ".mkv": "video/x-matroska", ".srt": "application/x-subrip",
                ".vtt": "text/vtt"}.get(Path(name).suffix, "application/octet-stream")
        if name == "not-media":
            mime = "text/html"
        if name == "video":
            mime = "audio/mpeg"  # Incorrect server hint. Trust the demuxed video.
        self.send_response(206 if request_range else 200)
        self.send_header("Content-Type", mime)
        self.send_header("Accept-Ranges", "bytes")
        if request_range:
            self.send_header("Content-Range", f"bytes {pos}-{len(data)-1}/{len(data)}")
        self.send_header("Content-Length", str(len(data)-pos))
        self.end_headers()
        try:
            if name == "slow.mp4" and pos == 0:
                self.wfile.write(data[:590000])
                self.wfile.flush()
                time.sleep(4.5)
                self.wfile.write(data[590000:])
            elif name == "retry.mp4" and count == 2:
                self.wfile.write(data[pos:pos + 65536])
                self.close_connection = True
            else:
                self.wfile.write(data[pos:])
        except OSError:
            pass


with tempfile.TemporaryDirectory(prefix="koukei-network-") as directory:
    def encode(*cmd):
        subprocess.run([options.ffmpeg, "-nostdin", "-v", "error", *cmd], cwd=directory, check=True)
    source = ["-f", "lavfi", "-i", "anullsrc=sample_rate=44100:channel_layout=stereo", "-t", "32"]
    encode("-f", "lavfi", "-i", "testsrc2=size=640x360:rate=24", *source,
           "-c:v", "libx264", "-preset", "ultrafast", "-g", "48", "-c:a", "aac",
           "-movflags", "+faststart", "-metadata", "title=Koukei Video", "movie.mp4")
    encode("-i", "movie.mp4", "-c", "copy", "-f", "hls", "-hls_time", "2", "-hls_playlist_type",
           "vod", "-hls_segment_filename", "part%d.ts", "vod.m3u8")
    encode("-i", "movie.mp4", "-c", "copy", "-f", "dash", "-seg_duration", "2", "vod.mpd")
    encode(*source, "-metadata", "title=Koukei Radio", "-metadata", "artist=Loopback", "music.mp3")
    media = {p.name: p.read_bytes() for p in Path(directory).iterdir()}
    media["not-media"] = b"<html>Expired</html>"
    media["broken.srt"] = b"<html>Expired</html>"
    media["test.ass"] = ("[Script Info]\nScriptType: v4.00+\nPlayResX: 640\nPlayResY: 360\n"
                         "[V4+ Styles]\nFormat: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding\n"
                         "Style: Default,Arial,24,&H00FFFFFF,&H000000FF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,1,0,2,10,10,10,1\n"
                         "[Events]\nFormat: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text\n"
                         "Dialogue: 0,0:00:00.00,0:00:28.00,Default,,0,0,0,,Koukei ASS\n").encode()
    media["test.srt"] = "1\n00:00:00,000 --> 00:00:28,000\nKoukei 网络字幕\n\n".encode()
    media["test.vtt"] = b"WEBVTT\n\n00:00:00.000 --> 00:00:28.000\nKoukei WEBVTT\n"
    hdr = Path(os.environ.get("KOUKEI_NETWORK_HDR", "artifacts/hdr-quality/hdr-4k60-detail.mkv"))
    if hdr.is_file():
        media["high.mkv"] = hdr.read_bytes()

with http.server.ThreadingHTTPServer(("127.0.0.1", 0), Stream) as server:
    origin = f"http://127.0.0.1:{server.server_port}"
    threading.Thread(target=server.serve_forever, daemon=True).start()
    tls = None
    try:
        script = Path(__file__).with_name("Run-WinUIRegression.ps1")
        env = dict(os.environ, KOUKEI_NETWORK_TEST=origin, NO_PROXY="127.0.0.1,localhost")
        env["KOUKEI_TEST_HIGH_RATE"] = "1" if "high.mkv" in media else "0"
        openssl = shutil.which("openssl") or r"C:\Program Files\Git\usr\bin\openssl.exe"
        if Path(openssl).is_file():
            with tempfile.TemporaryDirectory(prefix="koukei-test-tls-") as certs:
                subprocess.run([openssl, "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-keyout", "key.pem",
                                "-out", "test.pem", "-days", "1", "-subj", "/CN=localhost"],
                               cwd=certs, stderr=subprocess.DEVNULL, check=True)
                context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
                context.load_cert_chain(Path(certs) / "test.pem", Path(certs) / "key.pem")
            tls = http.server.ThreadingHTTPServer(("127.0.0.1", 0), Stream)
            tls.socket = context.wrap_socket(tls.socket, server_side=True)
            threading.Thread(target=tls.serve_forever, daemon=True).start()
            env["KOUKEI_TEST_TLS"] = f"https://127.0.0.1:{tls.server_port}/opaque"
        for key in list(env):
            if key.lower() in ("http_proxy", "https_proxy", "all_proxy"):
                env.pop(key)
        subprocess.run(["pwsh", "-NoProfile", "-File", str(script), "-Part", "Network", *args],
                       env=env, check=True)
        assert visits["radio"] >= 2, "radio did not reconnect"
        assert len(live_edge) >= 2 and all(actual == (seq + 4) % 16 for seq, actual in live_edge[:2]), live_edge
        assert not rejected and 65536 in ranges and visits["retry.mp4"] >= 3 and visits["stall.mp4"] >= 2
    finally:
        if tls:
            tls.shutdown()
            tls.server_close()
        server.shutdown()
        print("GETs", dict(visits), "rejected", rejected[:5], "reconnect offsets", ranges, "live segments", live_edge)
