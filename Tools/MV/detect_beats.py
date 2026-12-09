"""偵測歌曲每一拍的時間，給 MV 攝影棚的 MVBeatMap 使用（支援速度會變的歌）。

用法:
    python Tools/MV/detect_beats.py <音樂檔> <輸出.txt>
會產生:
    <輸出.txt>        每行一拍的時間（秒）
    <輸出>_click.wav  原曲加上節拍器點擊聲，用來試聽偵測得準不準
需要: pip install librosa soundfile
"""
import sys
import numpy as np
import librosa
import soundfile as sf

path, out = sys.argv[1], sys.argv[2]
y, sr = librosa.load(path, sr=22050, mono=True)
hop = 512
oenv = librosa.onset.onset_strength(y=y, sr=sr, hop_length=hop)
# 逐段估計速度，讓節拍追蹤可以跟上加速
tempo = librosa.feature.tempo(onset_envelope=oenv, sr=sr, hop_length=hop, aggregate=None, std_bpm=4, max_tempo=320)
_, beats = librosa.beat.beat_track(onset_envelope=oenv, sr=sr, hop_length=hop, bpm=tempo,
                                   tightness=60, units="time", trim=False)
beats = np.asarray(beats)
np.savetxt(out, beats, fmt="%.4f")
ibi = np.diff(beats)
print(f"{len(beats)} beats, {len(y) / sr:.1f}s")
for a in range(0, len(beats) - 8, max(1, len(beats) // 12)):
    print(f"  beat {a:4d} @ {beats[a]:6.2f}s  ~{60 / np.median(ibi[a:a + 8]):5.1f} BPM")
click = librosa.clicks(times=beats, sr=sr, length=len(y), click_freq=1500)
sf.write(out.rsplit(".", 1)[0] + "_click.wav", np.stack([y * 0.7, y * 0.5 + click * 0.6], 1), sr)
