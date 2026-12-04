#!/usr/bin/env python3
"""
Makes every sound file in My City from code. No recordings, no AI, nothing downloaded.

    python3 Audio/make_sounds.py              # everything
    python3 Audio/make_sounds.py crash_heavy_1 amb_park   # only these (name without .wav)

Needs only numpy. Writes 16-bit WAV files to Assets/Resources/Audio/<name>.wav, which the game's
Sfx class loads by name. Unity turns them into Vorbis on import (see Assets/Editor/AudioImportSettings.cs).
Everything is seeded, so running it again gives byte-identical files.

What is here (the sounds that follow live game state, like the engine, wind and tyre squeal, are made
at run time instead, in Assets/Scripts/Audio/CarAudio.cs):

  amb_*       Seamless stereo beds for the three kinds of place: street (low-rise), downtown, park.
  far_*       Distant one-shots the city sprinkles around you: sirens, horns, a jackhammer.
  bird_*      Park birds.
  horn_*      The taxi's horn (a loop that is held) and the honks of other drivers.
  crash_*     Light, medium and heavy impacts; scrape_loop for scraping along a wall; fire_loop for a wreck.
  engine_*    Starting up and dying.
  fare_*      Picking up and dropping off a passenger.
  upgrade_*, repair, ui_*   The shop, the garage and the menus.
  traffic_loop  The hum of a passing car (pitched and panned by the game).
"""
import hashlib
import os
import sys
import wave

import numpy as np

SR = 32000
ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
OUT = os.path.join(ROOT, "Assets", "Resources", "Audio")

# ---------------------------------------------------------------- basics


def seed_of(name):
    return int(hashlib.md5(name.encode()).hexdigest()[:8], 16)


def rng(seed):
    return np.random.default_rng(seed)


def n_of(seconds):
    return int(round(seconds * SR))


def tt(n):
    return np.arange(n) / SR


def noise(n, r):
    return r.standard_normal(n)


def env(n, tau, attack=0.002):
    t = tt(n)
    a = np.minimum(1.0, t / attack) if attack > 0 else 1.0
    return a * np.exp(-t / tau)


def spectral(x, gain):
    X = np.fft.rfft(x)
    f = np.fft.rfftfreq(len(x), 1 / SR) + 1e-6
    return np.fft.irfft(X * gain(f), len(x))


def lowpass(x, fc, order=2):
    return spectral(x, lambda f: 1 / np.sqrt(1 + (f / fc) ** (2 * order)))


def highpass(x, fc, order=2):
    return spectral(x, lambda f: 1 / np.sqrt(1 + (fc / f) ** (2 * order)))


def bandpass(x, lo, hi, order=2):
    return spectral(x, lambda f: 1 / np.sqrt(1 + (lo / f) ** (2 * order)) / np.sqrt(1 + (f / hi) ** (2 * order)))


def resonance(x, centre, width):
    return spectral(x, lambda f: 1 / (1 + ((f - centre) / width) ** 2))


def lfo(n, cycles, phase=0.0):
    """A sine that makes a whole number of cycles over n samples, so a loop stays seamless."""
    return np.sin(2 * np.pi * (cycles * np.arange(n) / n + phase))


def wobble(n, r, cycles_max=6, depth=1.0):
    """Smooth random 0..1 signal that wraps round, for loops (low-passed noise is circular)."""
    x = noise(n, r)
    x = lowpass(x, cycles_max * SR / n, 3)
    x = x / (np.max(np.abs(x)) + 1e-9)
    return 0.5 + 0.5 * depth * x


def osc(freq, n=None):
    if np.isscalar(freq):
        return np.sin(2 * np.pi * freq * np.arange(n) / SR)
    return np.sin(2 * np.pi * np.cumsum(freq) / SR)


def harmonic(freq, n, count=12, rolloff=1.0):
    f = np.full(n, float(freq)) if np.isscalar(freq) else freq
    phase = 2 * np.pi * np.cumsum(f) / SR
    out = np.zeros(n)
    for k in range(1, count + 1):
        if np.max(f) * k > SR * 0.45:
            break
        out += np.sin(k * phase) / k ** rolloff
    return out


def thump(n, f0, tau, drop=0.5, drop_tau=0.03):
    t = tt(n)
    f = f0 * (1 + drop * np.exp(-t / drop_tau))
    return osc(f) * env(n, tau, 0.002)


def place(buf, sig, start, gain=1.0, wrap=False):
    start = int(start)
    if wrap:
        idx = (start + np.arange(len(sig))) % len(buf)
        np.add.at(buf, idx, sig * gain)
    else:
        end = min(len(buf), start + len(sig))
        if end > start:
            buf[start:end] += sig[: end - start] * gain
    return buf


def fft_convolve(a, b):
    N = len(a) + len(b) - 1
    size = 1 << (N - 1).bit_length()
    return np.fft.irfft(np.fft.rfft(a, size) * np.fft.rfft(b, size), size)[:N]


def reverb(x, seconds=1.0, wet=0.25, seed=7, bright=4000):
    r = rng(seed)
    n = n_of(seconds)
    ir = lowpass(noise(n, r) * np.exp(-np.arange(n) / SR / (seconds / 5)), bright)
    ir /= np.sqrt(np.sum(ir ** 2))
    y = fft_convolve(x, ir)
    x = np.pad(x, (0, len(y) - len(x)))
    return x + wet * y


def distant(x, cutoff=2200, seconds=1.4, wet=0.5, seed=3):
    """Makes a sound seem far away: the highs go, it blurs, there is room around it."""
    return reverb(lowpass(x, cutoff, 2), seconds, wet, seed, bright=1800)


def bell(freq, n, tau, ratios=(1.0, 2.0, 2.76, 5.4), amps=(1.0, 0.5, 0.35, 0.18)):
    out = np.zeros(n)
    for i, (rt, a) in enumerate(zip(ratios, amps)):
        out += a * osc(freq * rt, n) * env(n, tau / (1 + 0.7 * i), 0.0008)
    return out


def click(n_len, r, tau=0.002, lo=1500, hi=9000):
    return bandpass(noise(n_len, r), lo, hi) * env(n_len, tau, 0.0002)


def fades(x, fin=0.002, fout=0.02):
    x = x.copy()
    a, b = n_of(fin), n_of(fout)
    if a:
        x[:a] *= np.linspace(0, 1, a)
    if b:
        x[-b:] *= np.linspace(1, 0, b)
    return x


def normalise(x, peak=0.89):
    m = np.max(np.abs(x))
    return x * (peak / m) if m > 0 else x


def normalise_rms(x, rms=0.09, ceiling=0.9):
    """For loops: set how loud they are on average, and only then check the peak."""
    r = np.sqrt(np.mean(x ** 2))
    x = x * (rms / r)
    m = np.max(np.abs(x))
    return x * (ceiling / m) if m > ceiling else x


def write(path, x):
    os.makedirs(os.path.dirname(path), exist_ok=True)
    x = np.asarray(x)
    stereo = x.ndim == 2
    data = np.clip(x, -1, 1)
    pcm = (data * 32767).astype("<i2")
    with wave.open(path, "wb") as w:
        w.setnchannels(2 if stereo else 1)
        w.setsampwidth(2)
        w.setframerate(SR)
        w.writeframes(pcm.tobytes())


# ---------------------------------------------------------------- registry
SOUNDS = {}   # name -> (function(r) -> samples, kind) ; kind: "sfx" | "loop" | "bed"


def sound(name, kind="sfx", peak=0.89):
    def reg(fn):
        SOUNDS[name] = (fn, kind, peak)
        return fn
    return reg


def variants(base, count, kind="sfx", peak=0.89):
    """Registers base_1..base_N from one function that takes (rng, index)."""
    def reg(fn):
        for i in range(1, count + 1):
            SOUNDS[f"{base}_{i}"] = ((lambda r, i=i: fn(r, i)), kind, peak)
        return fn
    return reg


def pan_gains(p):
    """p from -1 (left) to 1 (right): equal-power pan."""
    a = (np.asarray(p) + 1) * np.pi / 4
    return np.cos(a), np.sin(a)


# ---------------------------------------------------------------- city ambience beds

def pass_by(m, r, loud=1.0):
    """One car going past, far off: a hum that glides down (Doppler) under a wash of road noise."""
    t = np.arange(m) / m
    e = np.exp(-((t - 0.5) / 0.2) ** 2)
    f0 = r.uniform(60, 95) * (1.07 - 0.14 * t)
    tone = lowpass(harmonic(f0, m, 14, 1.2), 650)
    roar = bandpass(noise(m, r), 160, 1300)
    return (0.5 * tone + 0.45 * roar) * e * loud


def city_bed(r, seed_off, traffic=1.0, passes=7, hum=1.0, murmur=0.0, wind=0.0, length=16.0):
    n = n_of(length)
    L, R = np.zeros(n), np.zeros(n)
    for ch, buf in enumerate((L, R)):
        rr = rng(seed_off * 10 + ch)
        rumble = lowpass(highpass(noise(n, rr), 45), 230) * (0.55 + 0.35 * wobble(n, rr, 3))
        wash = bandpass(noise(n, rr), 260, 1700) * 0.07 * (0.4 + wobble(n, rr, 5))
        hiss = bandpass(noise(n, rr), 3000, 9000) * 0.012
        buf += traffic * (rumble * 0.55 + wash) + hiss
    # Shared slow hum of ventilation and transformers (whole cycles, so it loops).
    for f, a in ((100, 0.020), (150, 0.012), (200, 0.007), (60, 0.012)):
        h = a * hum * np.sin(2 * np.pi * f * tt(n)) * (0.8 + 0.2 * lfo(n, 2))
        L += h
        R += h * 0.9
    # Cars passing in the distance, drifting left or right.
    rp = rng(seed_off * 10 + 5)
    for i in range(passes):
        dur = rp.uniform(3.0, 5.5)
        m = n_of(dur)
        start = rp.integers(0, n)
        sig = pass_by(m, rp, rp.uniform(0.5, 1.0) * traffic)
        d = 1 if rp.random() < 0.5 else -1
        gl, gr = pan_gains(np.linspace(-0.8, 0.8, m) * d)
        place(L, sig * gl, start, 0.5, wrap=True)
        place(R, sig * gr, start, 0.5, wrap=True)
    if murmur > 0:
        rm = rng(seed_off * 10 + 6)
        for buf in (L, R):
            buf += murmur * crowd(n, rm)
    if wind > 0:
        rw = rng(seed_off * 10 + 7)
        for buf in (L, R):
            g = bandpass(noise(n, rw), 250, 1100) * (0.35 + 0.65 * wobble(n, rw, 2))
            buf += wind * g * 0.12
    return L, R


def crowd(n, r, voices=14):
    """People talking a long way off: voiced buzz shaped by vowel resonances, chopped into syllables."""
    out = np.zeros(n)
    t = tt(n)
    for _ in range(voices):
        f0 = r.uniform(95, 230)
        wob = 1 + 0.03 * lfo(n, r.integers(2, 9), r.random())
        sig = harmonic(f0 * wob, n, 20, 1.0)
        f1, f2 = r.uniform(350, 750), r.uniform(1100, 2300)
        sig = resonance(sig, f1, 140) + 0.6 * resonance(sig, f2, 260)
        syl = wobble(n, r, int(5.0 * n / SR), 1.0) ** 3
        out += sig * syl
    out = lowpass(out, 3000)
    return out / (np.max(np.abs(out)) + 1e-9) * 0.5


@sound("amb_street", "bed")
def amb_street(r):
    L, R = city_bed(r, 1, traffic=1.0, passes=6, hum=0.8, murmur=0.0, wind=0.4)
    return np.stack([normalise_rms(L, 0.11), normalise_rms(R, 0.11)], axis=1)


@sound("amb_downtown", "bed")
def amb_downtown(r):
    L, R = city_bed(r, 2, traffic=1.45, passes=11, hum=1.6, murmur=0.55, wind=0.7)
    return np.stack([normalise_rms(L, 0.14), normalise_rms(R, 0.14)], axis=1)


def tweet(kind, r):
    """One bird phrase as samples. Kinds: 0 rising pair, 1 trill, 2 falling whistle, 3 warble."""
    if kind == 0:
        parts = []
        for f0, f1 in ((r.uniform(2800, 3300), r.uniform(3800, 4400)), (r.uniform(3000, 3500), r.uniform(4200, 4900))):
            m = n_of(0.11)
            t = np.arange(m) / m
            f = f0 + (f1 - f0) * t ** 1.5
            parts.append(osc(f) * np.sin(np.pi * t) ** 1.5 * 0.9)
            parts.append(np.zeros(n_of(0.07)))
        return np.concatenate(parts)
    if kind == 1:
        parts = []
        base = r.uniform(3300, 4200)
        for i in range(r.integers(6, 10)):
            m = n_of(0.045)
            t = np.arange(m) / m
            f = base * (1 + 0.12 * np.sin(np.pi * t) - 0.05 * i / 8)
            parts.append(osc(f) * np.sin(np.pi * t) ** 1.2 * (1 - 0.04 * i))
            parts.append(np.zeros(n_of(0.03)))
        return np.concatenate(parts)
    if kind == 2:
        m = n_of(0.5)
        t = np.arange(m) / m
        f = r.uniform(3800, 4400) * (1 - 0.32 * t ** 0.8) + 60 * np.sin(2 * np.pi * 14 * t) * t
        return osc(f) * np.sin(np.pi * t) ** 0.7 * 0.8
    parts = []
    for _ in range(r.integers(5, 8)):
        m = n_of(r.uniform(0.06, 0.13))
        t = np.arange(m) / m
        f = r.uniform(2200, 4200) + r.uniform(-1200, 1200) * t
        mod = 1 + 0.15 * np.sin(2 * np.pi * r.uniform(20, 40) * t)
        parts.append(osc(f * mod) * np.sin(np.pi * t) ** 1.2 * 0.8)
        parts.append(np.zeros(n_of(0.02)))
    return np.concatenate(parts)


@variants("bird", 4)
def bird(r, i):
    x = tweet(i - 1, r)
    x = np.concatenate([x, np.zeros(n_of(0.1))])
    return reverb(x, 0.9, 0.3, seed=i, bright=6000)


@sound("amb_park", "bed")
def amb_park(r):
    n = n_of(16)
    L, R = np.zeros(n), np.zeros(n)
    rr = rng(41)
    # Far traffic, muffled by trees.
    for buf, s in ((L, 1), (R, 2)):
        r2 = rng(41 + s)
        buf += lowpass(highpass(noise(n, r2), 50), 180) * 0.09 * (0.5 + wobble(n, r2, 3))
        # Leaves.
        leaves = highpass(lowpass(noise(n, r2), 7500), 1800) * (0.1 + 0.9 * wobble(n, r2, 4) ** 2)
        buf += leaves * 0.03
        breeze = bandpass(noise(n, r2), 200, 900) * (0.2 + 0.8 * wobble(n, r2, 2))
        buf += breeze * 0.05
    # Birds, near and far, left and right.
    for _ in range(26):
        kind = int(rr.integers(0, 4))
        t0 = int(rr.integers(0, n))
        near = rr.random()
        phrase = tweet(kind, rr) * (0.04 + 0.28 * near ** 2)
        phrase = reverb(phrase, 0.6, 0.35, seed=int(rr.integers(1, 99)), bright=6000)
        gl, gr = pan_gains(rr.uniform(-0.9, 0.9))
        place(L, phrase * gl, t0, 1.0, wrap=True)
        place(R, phrase * gr, t0, 1.0, wrap=True)
    return np.stack([normalise_rms(L, 0.09), normalise_rms(R, 0.09)], axis=1)


# ---------------------------------------------------------------- horns

def horn_wave(f1, f2, n, grit=2.0):
    sig = 0.0
    for f, a in ((f1, 1.0), (f2, 0.9)):
        sig = sig + a * harmonic(f, n, 16, 0.85)
    sig = np.tanh(grit * sig / 6)
    sig = bandpass(sig, 220, 6500)
    return sig


@sound("horn_loop", "loop")
def horn_loop(r):
    n = SR  # 1 s: 400 and 500 Hz both fit whole times, so it loops without a click
    sig = horn_wave(400, 500, n, 2.4) * (1 + 0.025 * lfo(n, 14))
    return sig


@variants("horn_traffic", 3)
def horn_traffic(r, i):
    pairs = [(349, 440), (392, 494), (311, 392)]   # F4+A4, G4+B4, Eb4+G4: three different cars
    f1, f2 = pairs[i - 1]
    dur = [0.38, 0.7, 0.28][i - 1]
    n = n_of(dur)
    x = horn_wave(f1, f2, n, 2.2)
    a = np.minimum(1, tt(n) / 0.012) * np.minimum(1, (dur - tt(n)) / 0.045)
    x = x * a
    if i == 3:   # two quick taps
        gap = np.zeros(n_of(0.09))
        x = np.concatenate([x, gap, x])
    return reverb(x, 0.5, 0.12, seed=i, bright=5000)


@variants("far_horn", 3)
def far_horn(r, i):
    pairs = [(349, 440), (370, 466), (330, 415)]
    f1, f2 = pairs[i - 1]
    n = n_of([0.5, 0.35, 0.9][i - 1])
    x = horn_wave(f1, f2, n, 2.0)
    a = np.minimum(1, tt(n) / 0.02) * np.minimum(1, (n / SR - tt(n)) / 0.06)
    if i == 2:   # two honks
        x = np.concatenate([x * a, np.zeros(n_of(0.15)), x * a])
    else:
        x = x * a
    return distant(x, 1700, 1.8, 0.7, seed=i)


# ---------------------------------------------------------------- sirens and a jackhammer

def siren_wave(f_of_t, n):
    phase = 2 * np.pi * np.cumsum(f_of_t) / SR
    return np.tanh(3.0 * np.sin(phase)) + 0.3 * np.sin(2 * phase)


@sound("far_siren_1")
def far_siren_1(r):
    """A wail going by: slow rising and falling, with the pitch dropping as it passes."""
    n = n_of(9.0)
    t = tt(n)
    cyc = np.mod(t / 3.0, 1.0)
    sweep = np.where(cyc < 0.5, cyc * 2, 2 - cyc * 2)
    f = 650 * (1500 / 650) ** (sweep ** 1.4)
    f = f * (1.045 - 0.09 * t / t[-1])
    x = siren_wave(f, n)
    swell = np.exp(-((t - 4.3) / 2.4) ** 2)
    x = bandpass(x, 400, 4000) * swell
    return distant(x, 2600, 1.8, 0.45, seed=11)


@sound("far_siren_2")
def far_siren_2(r):
    """A yelp: the same siren in a hurry."""
    n = n_of(6.5)
    t = tt(n)
    cyc = np.mod(t / 0.32, 1.0)
    f = 700 * (1700 / 700) ** (np.where(cyc < 0.85, cyc / 0.85, 1 - (cyc - 0.85) / 0.15) ** 1.2)
    f = f * (1.04 - 0.08 * t / t[-1])
    x = bandpass(siren_wave(f, n), 400, 4200)
    x *= np.exp(-((t - 3.4) / 1.8) ** 2)
    return distant(x, 2400, 1.8, 0.45, seed=12)


@sound("far_jackhammer")
def far_jackhammer(r):
    n = n_of(4.2)
    out = np.zeros(n)
    t = tt(n)
    gate = np.clip((t - 0.15) / 0.1, 0, 1) * np.clip((3.9 - t) / 0.1, 0, 1)
    rate = 27.0
    k = 0
    pos = 0.15
    while pos < 3.9:
        m = n_of(0.05)
        hit = (bandpass(noise(m, r), 250, 2500) * env(m, 0.010, 0.0004)
               + osc(1900, m) * env(m, 0.012, 0.0004) * 0.25
               + thump(m, 110, 0.02) * 0.8)
        place(out, hit * (0.75 + 0.25 * r.random()), n_of(pos + r.normal(0, 0.0012)))
        pos += 1.0 / rate
        k += 1
    out = out * gate + 0.05 * lowpass(noise(n, r), 300) * gate   # the compressor engine's rumble
    return distant(out, 2000, 1.2, 0.5, seed=13)


# ---------------------------------------------------------------- crashes

def glass(n, r, density, length):
    out = np.zeros(n)
    for _ in range(density):
        f = r.uniform(3500, 10500)
        m = n_of(r.uniform(0.02, 0.07))
        s = osc(f, m) * env(m, r.uniform(0.01, 0.03), 0.0004)
        place(out, s, r.uniform(0, length) * SR, r.uniform(0.15, 0.6))
    return out


def crunch(n, r, hits, length, lo=500, hi=4500):
    out = np.zeros(n)
    for _ in range(hits):
        m = n_of(r.uniform(0.02, 0.09))
        s = bandpass(noise(m, r), r.uniform(lo, lo * 2.2), r.uniform(hi * 0.5, hi)) * env(m, r.uniform(0.01, 0.03), 0.0006)
        place(out, s, (r.random() ** 1.6) * length * SR, r.uniform(0.2, 0.8))
    return out


def metal_ring(n, r, base, count=4, tau=0.15):
    out = np.zeros(n)
    for _ in range(count):
        f = base * r.uniform(1.0, 4.5)
        out += osc(f, n) * env(n, tau * r.uniform(0.4, 1.2), 0.0008) * r.uniform(0.2, 0.7)
    return out


@variants("crash_light", 3)
def crash_light(r, i):
    n = n_of(0.55)
    x = thump(n, 95 + 10 * i, 0.07, 0.5) * 0.9
    x += bandpass(noise(n, r), 350, 3200) * env(n, 0.035) * 0.8
    x += metal_ring(n, r, 800 + 90 * i, 3, 0.1) * 0.25
    x += crunch(n, r, 5, 0.12) * 0.4
    return reverb(x, 0.5, 0.15, seed=20 + i)


@variants("crash_medium", 3)
def crash_medium(r, i):
    n = n_of(1.3)
    x = thump(n, 75 + 8 * i, 0.12, 0.6) * 1.1
    x += bandpass(noise(n, r), 250, 4000) * env(n, 0.07) * 0.8
    x += crunch(n, r, 14, 0.45) * 0.6
    x += metal_ring(n, r, 650 + 70 * i, 5, 0.25) * 0.3
    x += glass(n, r, 14, 0.7) * 0.5
    return reverb(x, 0.9, 0.22, seed=30 + i)


@variants("crash_heavy", 2)
def crash_heavy(r, i):
    n = n_of(2.4)
    t = tt(n)
    x = thump(n, 52 + 6 * i, 0.22, 0.7, 0.05) * 1.4
    x += bandpass(noise(n, r), 120, 4500) * env(n, 0.12) * 0.9
    x += crunch(n, r, 30, 0.9, 400, 5000) * 0.7
    # A groan of bending metal: ringing noise sliding down.
    groan = bandpass(noise(n, r), 300, 1400) * env(n, 0.4, 0.01)
    x += resonance(groan, 480 - 40 * i, 50) * 6 * 0.2
    x += metal_ring(n, r, 520 + 60 * i, 7, 0.5) * 0.35
    x += glass(n, r, 36, 1.3) * 0.55
    x += lowpass(noise(n, r), 400) * env(n, 0.5, 0.05) * 0.35   # debris rolling
    return reverb(x, 1.6, 0.3, seed=40 + i)


@sound("scrape_loop", "loop")
def scrape_loop(r):
    n = n_of(1.6)
    base = bandpass(noise(n, r), 700, 5200)
    lump = 0.35 + 0.65 * wobble(n, r, 14, 1.0) ** 2
    ring = resonance(noise(n, r), 1250, 90) * 8e-1 + resonance(noise(n, r), 2700, 160) * 5e-1
    grind = base * lump + 0.25 * ring * wobble(n, r, 6, 1.0)
    buzz = lowpass(noise(n, r), 220) * 0.3 * (0.4 + wobble(n, r, 9, 1.0))
    return grind + buzz


@sound("fire_loop", "loop")
def fire_loop(r):
    n = n_of(3.0)
    roar = lowpass(noise(n, r), 650) * (0.35 + 0.65 * wobble(n, r, 5, 1.0)) * 0.55
    out = roar.copy()
    for _ in range(int(3.0 * 34)):
        m = n_of(r.uniform(0.004, 0.02))
        s = bandpass(noise(m, r), r.uniform(900, 2500), r.uniform(4500, 9000)) * env(m, r.uniform(0.002, 0.007), 0.0002)
        place(out, s, r.integers(0, n), r.uniform(0.15, 1.0) ** 2 * 1.4, wrap=True)
    return out


@variants("land_thud", 2)
def land_thud(r, i):
    n = n_of(0.5)
    x = thump(n, 62 + 8 * i, 0.09, 0.5) * 1.0
    x += lowpass(noise(n, r), 900) * env(n, 0.04) * 0.5
    # The springs creak back.
    x += resonance(noise(n, r), 380 + 80 * i, 40) * env(n, 0.12, 0.03) * 0.25
    return x


# ---------------------------------------------------------------- the engine starting and dying

def firing_pulses(n, rate_of_t, r, jitter=0.1, tone=1.0):
    """An engine as a train of soft thumps whose rate can change: one thump per cylinder firing."""
    out = np.zeros(n)
    phase = np.cumsum(rate_of_t) / SR
    pulse_idx = np.where(np.diff(np.floor(phase)) > 0)[0]
    m = n_of(0.06)
    t = tt(m)
    for p in pulse_idx:
        a = 1.0 + jitter * r.uniform(-1, 1)
        s = np.sin(2 * np.pi * (70 + 40 * tone) * t) * np.exp(-t / 0.012) * a
        s += 0.4 * bandpass(noise(m, r), 200, 1800) * np.exp(-t / 0.01)
        place(out, s, p)
    return out


@sound("engine_start")
def engine_start(r):
    n = n_of(2.3)
    t = tt(n)
    # Starter motor: a whirr with a ratchety, labouring beat.
    cranks = 0.85
    mf = np.where(t < cranks, 85 + 25 * np.minimum(1, t / 0.2), 0)
    starter = np.tanh(2 * harmonic(np.maximum(mf, 1), n, 8, 1.0)) * (t < cranks)
    starter = starter * (0.65 + 0.35 * np.sin(2 * np.pi * 11 * t)) * np.minimum(1, t / 0.05) * np.minimum(1, (cranks - t) / 0.03 + 0.001).clip(0, 1)
    starter = bandpass(starter, 120, 3500) * 0.7
    # Slow cranking thumps under it, then it catches and settles to an idle.
    rate = np.where(t < 0.9, 6 + 3 * t, np.where(t < 1.3, 6 + (t - 0.9) * 40, 22 + 0 * t))
    pulses = firing_pulses(n, rate, r, 0.35)
    pulses *= np.clip((t - 0.15) / 0.5, 0, 1) * np.where(t < 0.9, 0.55, 1.0)
    idle = lowpass(harmonic(22.0, n, 30, 1.0), 900) * np.clip((t - 1.0) / 0.4, 0, 1) * 0.3
    x = starter + pulses * 1.0 + idle
    return reverb(bandpass(x, 50, 5000), 0.3, 0.08, seed=51)


@sound("engine_die")
def engine_die(r):
    n = n_of(2.0)
    t = tt(n)
    rate = 24 * np.exp(-t / 0.45) + 2.0
    pulses = firing_pulses(n, rate, r, 0.5)
    pulses *= np.exp(-np.maximum(0, t - 0.2) / 0.5)
    x = pulses
    # A few coughs, a hiss of steam, and the last clunk.
    for k, at in enumerate((0.55, 0.9, 1.25)):
        m = n_of(0.08)
        cough = (bandpass(noise(m, r), 150, 1800) + thump(m, 90, 0.03)) * env(m, 0.03) * (0.6 - 0.15 * k)
        place(x, cough, n_of(at))
    hiss = highpass(noise(n, r), 2500) * env(n, 0.5, 0.02) * 0.1
    x = x + hiss
    place(x, thump(n_of(0.2), 60, 0.06, 0.4) * 0.7 + metal_ring(n_of(0.2), r, 700, 3, 0.08) * 0.2, n_of(1.35))
    return reverb(x, 0.6, 0.12, seed=52)


# ---------------------------------------------------------------- doors, fares and money

def door_open(r):
    n = n_of(0.45)
    x = np.zeros(n)
    place(x, click(n_of(0.01), r, 0.003, 800, 6000) * 0.9, 0)
    place(x, thump(n_of(0.05), 220, 0.01) * 0.3, 0)
    place(x, lowpass(noise(n_of(0.22), r), 1100) * env(n_of(0.22), 0.1, 0.02) * 0.25, n_of(0.05))
    place(x, click(n_of(0.01), r, 0.003, 700, 5000) * 0.6, n_of(0.19))
    return x


def door_close(r):
    n = n_of(0.45)
    x = thump(n, 105, 0.045, 0.4) * 1.0
    x += lowpass(noise(n, r), 1400) * env(n, 0.03) * 0.8
    x += metal_ring(n, r, 500, 2, 0.05) * 0.15
    place(x, click(n_of(0.012), r, 0.004, 900, 6000) * 0.7, n_of(0.07))
    return x


@sound("door_close")
def door_close_s(r):
    return door_close(r)


@sound("fare_pickup")
def fare_pickup(r):
    n = n_of(2.4)
    x = np.zeros(n)
    place(x, door_open(r), 0)
    place(x, door_close(r), n_of(1.0), 0.95)
    # The meter starts: a two-note ding and a few ticks.
    place(x, bell(1760, n_of(0.9), 0.25) * 0.45 + bell(2349, n_of(0.9), 0.3) * 0.35, n_of(1.35))
    for k in range(3):
        place(x, click(n_of(0.01), r, 0.003, 1800, 7000) * 0.4, n_of(1.62 + 0.16 * k))
    return x


@sound("fare_dropoff")
def fare_dropoff(r):
    n = n_of(2.7)
    x = np.zeros(n)
    place(x, door_open(r), 0)
    # Cash register: the drawer's ratchet and slide, the bell, and coins.
    at = n_of(0.45)
    for k in range(5):
        place(x, click(n_of(0.008), r, 0.002, 1500, 6500) * 0.45, at + n_of(0.03 * k))
    place(x, bandpass(noise(n_of(0.2), r), 300, 2500) * env(n_of(0.2), 0.08, 0.01) * 0.25, at + n_of(0.15))
    place(x, bell(2637, n_of(1.3), 0.45, (1, 2.0, 2.4, 3.9), (1, 0.5, 0.3, 0.2)) * 0.5
         + bell(3322, n_of(1.3), 0.45, (1, 2.0, 2.4, 3.9), (1, 0.4, 0.3, 0.2)) * 0.28, at + n_of(0.2))
    for k in range(9):
        f = r.uniform(4200, 8800)
        m = n_of(0.35)
        place(x, osc(f, m) * env(m, r.uniform(0.04, 0.09), 0.0005) * r.uniform(0.1, 0.3), at + n_of(0.35 + r.uniform(0, 0.5)))
    place(x, door_close(r), n_of(1.75), 0.9)
    return x


@sound("upgrade_buy")
def upgrade_buy(r):
    n = n_of(1.2)
    x = np.zeros(n)
    for k in range(4):
        place(x, click(n_of(0.008), r, 0.002, 1200, 6000) * 0.4, n_of(0.025 * k))
    for k, f in enumerate((1047, 1319, 1568, 2093)):
        place(x, bell(f, n_of(0.8), 0.18) * (0.35 + 0.05 * k), n_of(0.09 + 0.085 * k))
    for k in range(6):
        f = r.uniform(5000, 9000)
        m = n_of(0.2)
        place(x, osc(f, m) * env(m, 0.05, 0.0005) * 0.12, n_of(0.35 + r.uniform(0, 0.35)))
    return x


@sound("upgrade_deny")
def upgrade_deny(r):
    n = n_of(0.5)
    x = np.zeros(n)
    for k in range(2):
        m = n_of(0.12)
        buzz = np.tanh(2 * harmonic(118.0 - 10 * k, m, 10, 1.0)) * np.minimum(1, tt(m) / 0.005) * np.minimum(1, (0.12 - tt(m)) / 0.02)
        place(x, bandpass(buzz, 90, 2200) * 0.8, n_of(0.16 * k))
    return x


@sound("repair")
def repair(r):
    n = n_of(2.2)
    x = np.zeros(n)
    # A ratchet wrench speeding up, two hammer clanks, and a spray at the end.
    at = 0.0
    gap = 0.14
    while at < 1.15:
        place(x, click(n_of(0.012), r, 0.003, 1000, 5500) * 0.7, n_of(at))
        place(x, thump(n_of(0.03), 300, 0.008) * 0.25, n_of(at))
        place(x, click(n_of(0.01), r, 0.002, 2500, 8000) * 0.3, n_of(at + gap * 0.45))
        at += gap
        gap = max(0.045, gap * 0.9)
    for t0 in (1.3, 1.6):
        m = n_of(0.5)
        place(x, (metal_ring(m, r, 900, 5, 0.18) * 0.5 + thump(m, 180, 0.02) * 0.5 + bandpass(noise(m, r), 800, 6000) * env(m, 0.01) * 0.6), n_of(t0))
    spray = highpass(noise(n_of(0.7), r), 3000) * np.sin(np.pi * np.linspace(0, 1, n_of(0.7))) * 0.14
    place(x, spray, n_of(1.55))
    place(x, bell(1568, n_of(0.8), 0.25) * 0.3, n_of(1.75))
    return x


# ---------------------------------------------------------------- menus

@sound("ui_move", peak=0.5)
def ui_move(r):
    n = n_of(0.07)
    return osc(1850, n) * env(n, 0.012, 0.0005) * 0.6 + click(n, r, 0.002, 2500, 9000) * 0.12


@sound("ui_click", peak=0.7)
def ui_click(r):
    n = n_of(0.16)
    f = 760 * (1 + 0.5 * np.exp(-tt(n) / 0.02))
    return osc(f) * env(n, 0.04, 0.0005) * 0.7 + bell(1480, n, 0.05) * 0.25 + click(n, r, 0.004, 1000, 7000) * 0.2


@sound("ui_back", peak=0.6)
def ui_back(r):
    n = n_of(0.14)
    f = 620 * (1 - 0.3 * (1 - np.exp(-tt(n) / 0.03)))
    return osc(f) * env(n, 0.035, 0.0005) * 0.7 + click(n, r, 0.003, 800, 5000) * 0.12


@sound("ui_open", peak=0.7)
def ui_open(r):
    n = n_of(0.3)
    t = tt(n)
    sw = bandpass(noise(n, r), 600, 5000) * np.sin(np.pi * np.minimum(1, t / 0.2) / 2) * np.exp(-t / 0.12) * 0.35
    sw = sw * (0.3 + 0.7 * t / 0.3)
    f = 520 * (1 + 0.9 * np.minimum(1, t / 0.12))
    return sw + osc(f) * env(n, 0.07, 0.003) * 0.35 + bell(1568, n, 0.08) * 0.15


@sound("ui_close", peak=0.7)
def ui_close(r):
    n = n_of(0.26)
    t = tt(n)
    sw = bandpass(noise(n, r), 500, 4000) * np.exp(-t / 0.07) * 0.4
    f = 980 * (1 - 0.45 * np.minimum(1, t / 0.12))
    return sw + osc(f) * env(n, 0.06, 0.003) * 0.35


# ---------------------------------------------------------------- passing traffic

@sound("traffic_loop", "loop")
def traffic_loop(r):
    """A car's engine and tyres, 2 s long. The game bends the pitch with the car's speed."""
    n = n_of(2.0)
    f = 50.0   # 100 whole cycles in 2 s
    eng = lowpass(harmonic(f, n, 24, 1.05), 1100)
    eng *= 1 + 0.12 * lfo(n, 100 * 0.5)   # the firing roughness
    tyre = bandpass(noise(n, r), 250, 1800) * (0.5 + 0.2 * wobble(n, r, 6))
    return 0.55 * eng + 0.45 * tyre


# ---------------------------------------------------------------- driver

def main(names):
    count = 0
    for name, (fn, kind, peak) in SOUNDS.items():
        if names and name not in names:
            continue
        x = np.asarray(fn(rng(seed_of(name))), dtype=float)
        if kind == "sfx":
            x = normalise(fades(x, 0.0005, 0.012), peak)
        elif kind == "loop":
            x = normalise(x, 0.7)
        # Beds were already set to an average loudness (normalise_rms), so they sit in the mix evenly.
        write(os.path.join(OUT, name + ".wav"), x)
        print(f"  {name}.wav  {len(x) / SR:.2f}s{' stereo' if x.ndim == 2 else ''}")
        count += 1
    if names and count != len(names):
        missing = sorted(set(names) - set(SOUNDS))
        if missing:
            print("unknown:", ", ".join(missing))
            sys.exit(1)


if __name__ == "__main__":
    main(set(sys.argv[1:]))
