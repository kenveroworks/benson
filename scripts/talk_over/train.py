#!/usr/bin/env python3
"""Trains the talk-over detector on the scenes of scenes.swift and writes Resources/Shared/talk-over.json.

    train.py <out.json> <held-out set> <set> [<set> ...]       (a set is <name>.f16 with <name>.tsv; needs numpy and torch)

A dense layer, a small recurrent one, and two outputs: is somebody speaking, and how much of each band is theirs.
Settings: STEPS, SEED.
"""
import base64
import copy
import json
import os
import sys

import numpy as np
import torch
from torch import nn

BANDS = 32
INPUTS = BANDS * 5 + 4
LEARNED = INPUTS - 4  # which input says how much of its own voice Benson has heard so far
ROW = INPUTS + 2 * BANDS + 2  # inputs, share of each band to keep, level of each band, the person's level, under test
MIDDLE, MEMORY = 96, 128
AHEAD = 2  # the shares are for the block this many before
SPEAKS = -6.2  # log power from which the person is speaking
HOLD = 10  # blocks a word counts for after its end: a short one is over before it can be told
STEPS = int(os.environ.get("STEPS", 5000))
LENGTH, BATCH = 400, 32


def load(name):
    rows, out, at = np.memmap(name + ".f16", np.float16, "r").reshape(-1, ROW), [], 0
    for line in open(name + ".tsv"):
        f = line.rstrip("\n").split("\t")
        out.append({"kind": f[1], "start": int(f[6]), "rows": rows[at : at + int(f[7])]})
        at += int(f[7])
    return out


class Detector(nn.Module):
    def __init__(self):
        super().__init__()
        self.dense, self.gru = nn.Linear(INPUTS, MIDDLE), nn.GRU(MIDDLE, MEMORY, batch_first=True)
        self.score, self.gains = nn.Linear(MEMORY, 1), nn.Linear(MEMORY, BANDS)

    def forward(self, x, drop=0.0):
        z = nn.functional.dropout(torch.tanh(self.dense(x)), drop, self.training)
        z = nn.functional.dropout(self.gru(z)[0], drop, self.training)
        return self.score(z)[..., 0], torch.sigmoid(self.gains(z))


def speaking(scene):
    return (scene["rows"][:, INPUTS + 2 * BANDS] > SPEAKS) & (scene["kind"] in ("said", "talk"))


def train(scenes, seed=0):
    torch.manual_seed(seed)
    dice, net = np.random.default_rng(seed), Detector()
    scenes = [s for s in scenes if len(s["rows"]) > LENGTH + 2]
    weight = np.array([1.3 if s["kind"] == "said" else 1.0 for s in scenes])
    voiced = [np.flatnonzero(speaking(s)) for s in scenes]
    optimizer = torch.optim.AdamW(net.parameters(), 3e-3, weight_decay=0.01)
    schedule = torch.optim.lr_scheduler.OneCycleLR(optimizer, 4e-3, total_steps=STEPS, pct_start=0.1)
    average = copy.deepcopy(net)
    for step in range(STEPS):
        rows, said = np.zeros((BATCH, LENGTH, ROW), np.float32), np.zeros((BATCH, LENGTH), np.float32)
        for b, j in enumerate(dice.choice(len(scenes), BATCH, p=weight / weight.sum())):
            all_rows, at = scenes[j]["rows"], dice.integers(0, len(scenes[j]["rows"]) - LENGTH)
            if len(voiced[j]) and dice.random() < 0.6:
                near = voiced[j][dice.integers(len(voiced[j]))] - dice.integers(40, LENGTH - 20)
                at = int(np.clip(near, 0, len(all_rows) - LENGTH))
            rows[b] = all_rows[at : at + LENGTH]
            if scenes[j]["kind"] in ("said", "talk"):
                before = min(at, HOLD)
                is_loud = (all_rows[at - before : at + LENGTH, INPUTS + 2 * BANDS] > SPEAKS).astype(np.float32)
                said[b] = np.convolve(is_loud, np.ones(HOLD + 1))[before : before + LENGTH] > 0
        rows, said = torch.tensor(rows), torch.tensor(said)
        noise = torch.randn(BATCH, LENGTH, INPUTS) * 0.2 + torch.randn(BATCH, 1, INPUTS) * 0.4
        noise[..., LEARNED] = 0
        net.train()
        score, gains = net(rows[..., :INPUTS] + noise, drop=0.15)

        keep, level = rows[:, :-AHEAD, INPUTS : INPUTS + BANDS], 10 ** rows[:, :-AHEAD, INPUTS + BANDS : INPUTS + 2 * BANDS]
        off = torch.log10(gains[:, AHEAD:] ** 2 * level + 3e-7) - torch.log10(keep**2 * level + 3e-7)
        loss_gains = (off**2 * torch.where(off < 0, 1.3, 1.0))[:, 30:].mean()
        loss_score = nn.functional.binary_cross_entropy_with_logits(score, said, reduction="none") * torch.where(said > 0, 1.0, 2.0)
        # The worst moments of a stretch without anybody count extra: one is enough to interrupt a reply.
        smooth = nn.functional.avg_pool1d(score[:, None], 6, 1)[:, 0]
        near = nn.functional.max_pool1d(said[:, None], 32, 1)[:, 0]
        n = min(smooth.shape[1], near.shape[1])
        worst = (smooth[:, -n:] - 100 * near[:, -n:]).topk(8, 1).values
        loss = loss_score[:, 30:].mean() + loss_gains + 0.15 * nn.functional.softplus(worst).mean()

        optimizer.zero_grad()
        loss.backward()
        nn.utils.clip_grad_norm_(net.parameters(), 1)
        optimizer.step()
        schedule.step()
        with torch.no_grad():
            share = min(0.998, step / (step + 20))
            for slow, fast in zip(average.parameters(), net.parameters()):
                slow.mul_(share).add_(fast, alpha=1 - share)
        if step % 500 == 499:
            print(f"step {step + 1}: loss {loss.item():.3f}", flush=True)
    return average.eval()


def report(net, scenes):
    """At a few scores: replies with a false alarm, people noticed, how fast, and noises taken for one."""
    alarms, people, noises = [], [], []
    with torch.no_grad():
        for s in scenes:
            rows = np.array(s["rows"], np.float32)
            score = np.convolve(net(torch.tensor(rows[None, :, :INPUTS]))[0][0].numpy(), np.ones(6) / 6)[: len(rows)]
            knows, voiced = rows[:, LEARNED] >= 0.999, np.flatnonzero(speaking(s))
            alone = knows if s["kind"] == "own" else knows & (np.arange(len(rows)) < s["start"] - 6)
            if alone.any():
                alarms.append(score[alone].max())
            if len(voiced) > 4 and knows[voiced[0]]:
                people.append(score[voiced[0] : voiced[-1] + 18])
            if s["kind"] == "noise" and knows[min(s["start"], len(rows) - 1)]:
                noises.append(score[s["start"] :].max())
    for limit in (2, 3, 4, 5):
        delays = [np.argmax(p > limit) * 16 for p in people if p.max() > limit]
        print(f"score {limit}: {sum(a > limit for a in alarms)} false alarms in {len(alarms)} replies, {len(delays)} of {len(people)} "
              f"people noticed after {np.median(delays) if delays else 0:.0f} ms, {sum(n > limit for n in noises)} of {len(noises)} noises")


def export(net, path):
    def packed(tensor):
        v = tensor.detach().numpy().astype(np.float64).ravel()
        scale = max(abs(v).max(), 1e-9) / 32767
        whole = np.round(v / scale).clip(-32767, 32767).astype("<i2")
        return {"scale": float(f"{scale:.9g}"), "values": base64.b64encode(whole.tobytes()).decode()}

    names = {"inWeights": "dense.weight", "inBias": "dense.bias", "gateInput": "gru.weight_ih_l0", "gateMemory": "gru.weight_hh_l0",
             "gateInputBias": "gru.bias_ih_l0", "gateMemoryBias": "gru.bias_hh_l0", "scoreWeights": "score.weight",
             "scoreBias": "score.bias", "gainWeights": "gains.weight", "gainBias": "gains.bias"}
    values = net.state_dict()
    comment = ("Tells a person from what is left of Benson's own voice in the microphone, and how much of each band to keep. "
               "Learned only from speech-like sound made by code (Tests/JarvisTests/TalkOverSpeech.swift, scripts/talk_over). "
               "16-bit little-endian numbers, base64, times scale.")
    with open(path, "w") as file:
        json.dump({"comment": comment, "bands": BANDS, "middle": MIDDLE, "memory": MEMORY, "ahead": AHEAD,
                   "arrays": {ours: packed(values[theirs]) for ours, theirs in names.items()}}, file, indent=2)


if __name__ == "__main__":
    if len(sys.argv) < 4:
        sys.exit(__doc__)
    trained = train([s for name in sys.argv[3:] for s in load(name)], int(os.environ.get("SEED", 0)))
    report(trained, load(sys.argv[2]))
    export(trained, sys.argv[1])
