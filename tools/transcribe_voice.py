"""Transcribes her voice lines on this machine with faster-whisper. Nothing is uploaded; only the model is downloaded.

Usage: transcribe_voice.py <voice_dir> <output.json> <model_dir>
Output holds text from third-party audio, so it stays in assets_private (gitignored).
"""
import hashlib
import json
import pathlib
import subprocess
import sys

from faster_whisper import WhisperModel

MODEL = "large-v3"


def duration(path):
    result = subprocess.run(["ffprobe", "-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", str(path)],
                            capture_output=True, text=True, check=True)
    return round(float(result.stdout.strip()), 2)


def main():
    voice_dir, output, model_dir = sys.argv[1:4]
    model = WhisperModel(MODEL, device="cpu", compute_type="int8", download_root=model_dir)
    lines = []
    seen = {}
    for path in sorted(pathlib.Path(voice_dir).glob("*.ogg")):
        digest = hashlib.sha256(path.read_bytes()).hexdigest()
        duplicate_of = seen.setdefault(digest, path.name)
        # A condition on earlier text makes a short clip echo the previous one, so each clip starts clean.
        segments, info = model.transcribe(str(path), beam_size=5, vad_filter=False, condition_on_previous_text=False)
        segments = list(segments)
        lines.append({
            "file": path.name,
            "seconds": duration(path),
            "duplicate_of": duplicate_of if duplicate_of != path.name else None,
            "language": info.language,
            "language_probability": round(info.language_probability, 2),
            "text": " ".join(s.text.strip() for s in segments),
            "avg_logprob": round(min((s.avg_logprob for s in segments), default=0.0), 2),
            "no_speech_prob": round(max((s.no_speech_prob for s in segments), default=1.0), 2),
        })
        print(path.name, "|", info.language, "|", lines[-1]["text"], flush=True)
    with open(output, "w", encoding="utf8") as file:
        json.dump(lines, file, ensure_ascii=False, indent=1)
    print("written", output, len(lines))


if __name__ == "__main__":
    main()
