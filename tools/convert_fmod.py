#!/usr/bin/env python3
"""Convert the game's FMOD Studio banks into the event programs and samples the engine plays (Impl/Fmod).

    convert_fmod.py --game <game folder> --out <GameData dir> [--work work/fmod]
    convert_fmod.py --index-only --out <GameData dir>     (index.json's bankInfo again from the programs there)

The banks (StreamingAssets/*.bank, FMOD Studio bank version 142) hold the events' graph in <name>.bank and their
samples in <name>.assets.bank (loaded) and <name>.streams.bank (streamed), each an FSB5 of Vorbis samples, encrypted
with the project's key (FMODUnity's Settings asset; found by trying the game's short strings on the first FSB).

- tools/fmod_metadata (FModBankParser, built into <work>/tool) reads every bank's graph, and with --fsb rebuilds an
  FSB's Vorbis samples as standard Ogg files without re-encoding them.
- Each sample becomes <out>/audio/fmod_<hash>.ogg: an ordinary clip to the engine (stage_console packs it with the
  game's AudioClips).
- Each bank with events or buses becomes <out>/fmod/<bank>.json, its program (compile_bank: instruments, buses,
  events with their timelines, transitions and parameters; Spire360's converter, which reads the same bank version),
  and <out>/fmod/index.json lists the events' banks and the strings bank's paths, and per bank (bankInfo) its
  parameters and whether it is parsed when the game loads it ("eager": other banks' programs name its buses, or its
  buses have paths: Master). The engine registers a bank's parameters when the game loads it and parses the rest
  of its program when one of its events is first asked for: the game loads every bank at boot (FMODUnity's Load
  All), and their programs were 14 MB of the heap, 16 of the 33 banks DLC content.

Reads the game folder only; the intermediate FSBs and Ogg files stay in <work>.
"""
import argparse
import hashlib
import json
import os
import re
import shutil
import struct
import subprocess
import sys
import time
import uuid

import numpy

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
ZERO = '00000000-0000-0000-0000-000000000000'
RATES = (4000, 8000, 11000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 96000)
REV = numpy.array([int('{:08b}'.format(i)[::-1], 2) for i in range(256)], dtype=numpy.uint8)

# FModBankParser 1.2.0 names DSP types with the newer enum, which removed three plugin slots and ENVELOPEFOLLOWER;
# version 142 banks store the earlier numbers (Spire360's converter: the spatializer reads as LOUDNESS_METER).
PARSER_DSP_NAMES = ('UNKNOWN MIXER OSCILLATOR LOWPASS ITLOWPASS HIGHPASS ECHO FADER FLANGE DISTORTION NORMALIZE '
                    'LIMITER PARAMEQ PITCHSHIFT CHORUS ITECHO COMPRESSOR SFXREVERB LOWPASS_SIMPLE DELAY TREMOLO SEND '
                    'RETURN HIGHPASS_SIMPLE PAN THREE_EQ FFT LOUDNESS_METER CONVOLUTIONREVERB CHANNELMIX TRANSCEIVER '
                    'OBJECTPAN MULTIBAND_EQ MULTIBAND_DYNAMICS').split()
BANK_DSP_NAMES = PARSER_DSP_NAMES[:15] + ['VSTPLUGIN', 'WINAMPPLUGIN'] + PARSER_DSP_NAMES[15:21] + ['LADSPAPLUGIN'] + \
    PARSER_DSP_NAMES[21:28] + ['ENVELOPEFOLLOWER'] + PARSER_DSP_NAMES[28:]


def effect_type(value, version):
    if version != 142:
        raise ValueError('unverified Studio DSP enum for bank version %s' % version)
    number = PARSER_DSP_NAMES.index(value.removeprefix('FMOD_DSP_TYPE_')) if isinstance(value, str) else value
    if not 0 <= number < len(BANK_DSP_NAMES):
        raise ValueError('unsupported Studio DSP type %s' % number)
    return BANK_DSP_NAMES[number]


def chunks(data, start=12, end=None):
    """RIFF chunks with absolute offsets; LIST contents recursively."""
    if end is None:
        if len(data) < 12 or data[:4] != b'RIFF' or data[8:12] != b'FEV ':
            raise ValueError('not an FMOD Studio bank')
        end = struct.unpack_from('<I', data, 4)[0] + 8
    pos = start
    while pos + 8 <= end:
        if data[pos] == 0:
            pos += 1
        if pos + 8 > end:
            break
        tag, size = struct.unpack_from('<4sI', data, pos)
        stop = pos + 8 + size
        if stop > end:
            raise ValueError('bank chunk exceeds parent')
        if tag == b'LIST' and size >= 4:
            yield from chunks(data, pos + 12, stop)
        else:
            yield tag, pos + 8, stop
        pos = stop


def decrypt(data, key):
    """FMOD's FSB encryption: each byte's bits reversed, then XOR the key (from the FSB's first byte)."""
    a = REV[numpy.frombuffer(data, dtype=numpy.uint8)]
    k = numpy.frombuffer(key, dtype=numpy.uint8)
    a ^= numpy.resize(k, a.shape[0])
    return a.tobytes()


def find_fsb(data, start, end, key):
    """The FSB5 inside a SND chunk: (offset, bytes) decrypted. Studio aligns it a little way into the chunk."""
    for off in range(start, min(start + 4096, end - 64)):
        if key is None:
            if data[off:off + 4] == b'FSB5':
                break
        elif decrypt(data[off:off + 4], key) == b'FSB5':
            break
    else:
        return None
    head = data[off:off + 64] if key is None else decrypt(data[off:off + 64], key)
    version, = struct.unpack_from('<I', head, 4)
    sizes = struct.unpack_from('<3I', head, 12)
    size = (60 if version else 64) + sum(sizes)
    if off + size > end:
        raise ValueError('truncated FSB5')
    raw = data[off:off + size]
    return raw if key is None else decrypt(raw, key)


def find_key(data_dir, banks_dir):
    """The project's FSB key: a short string of the game's that turns the first FSB's header into 'FSB5'."""
    sample = None
    for name in sorted(os.listdir(banks_dir)):
        if name.endswith('.assets.bank'):
            d = open(os.path.join(banks_dir, name), 'rb').read()
            for tag, s, e in chunks(d):
                if tag == b'SND ':
                    sample = (d, s, e)
                    break
        if sample:
            break
    if sample is None:
        return None
    d, s, e = sample
    if find_fsb(d, s, e, None) is not None:
        return None   # not encrypted
    pattern = re.compile(rb'[\x08-\x40]\x00\x00\x00([0-9A-Za-z_\-]{8,64})')
    for fn in ('resources.assets', 'globalgamemanagers.assets', 'globalgamemanagers'):
        p = os.path.join(data_dir, fn)
        if not os.path.exists(p):
            continue
        raw = open(p, 'rb').read()
        tried = set()
        for m in pattern.finditer(raw):
            cand = m.group(1)
            if len(cand) != raw[m.start()] or cand in tried:
                continue
            tried.add(cand)
            try:
                if find_fsb(d, s, e, cand) is not None:
                    return cand
            except ValueError:
                continue
    raise SystemExit('the banks are encrypted and no key was found among the game\'s strings')


def fsb_samples(data):
    """FSB5 sample facts, including loop points."""
    version, count, headers, names, payload, mode = struct.unpack_from('<6I', data, 4)
    if mode != 15:
        raise ValueError('FSB5 codec %d (only Vorbis, 15, is rebuilt)' % mode)
    base = 60 if version else 64
    pos, limit = base, base + headers
    result = []
    for index in range(count):
        bits, = struct.unpack_from('<Q', data, pos)
        pos += 8
        info = dict(frames=bits >> 34, rate=RATES[(bits >> 1) & 15], channels=(1, 2, 6, 8)[(bits >> 5) & 3],
                    loop_start=0, loop_end=0)
        more = bits & 1
        while more:
            extra, = struct.unpack_from('<I', data, pos)
            size, kind, more = (extra >> 1) & 0xffffff, extra >> 25, extra & 1
            pos += 4
            if kind == 1 and size >= 1:
                info['channels'] = data[pos]
            elif kind == 2 and size >= 4:
                info['rate'], = struct.unpack_from('<I', data, pos)
            elif kind == 3 and size >= 8:
                begin, last = struct.unpack_from('<II', data, pos)
                if begin <= last < info['frames']:
                    info.update(loop_start=begin, loop_end=last + 1)
            pos += size
        result.append(info)
    return result


def ogg_crc(page):
    crc = 0
    for byte in page:
        crc ^= byte << 24
        for _ in range(8):
            crc = ((crc << 1) ^ (0x04c11db7 if crc & 0x80000000 else 0)) & 0xffffffff
    return crc


def trim_ogg(data, frames):
    """The FSB's frame count on the rebuilt Ogg's last page (the rebuilder estimates it from block sizes)."""
    pos, last = 0, None
    while pos < len(data):
        if data[pos:pos + 4] != b'OggS':
            raise ValueError('invalid rebuilt Ogg page')
        segments = data[pos + 26]
        end = pos + 27 + segments + sum(data[pos + 27:pos + 27 + segments])
        if data[pos + 5] & 4:
            last = pos
        pos = end
    if last is None or struct.unpack_from('<Q', data, last + 6)[0] == frames:
        return data
    page = bytearray(data[last:])
    struct.pack_into('<Q', page, 6, frames)
    page[22:26] = b'\0' * 4
    struct.pack_into('<I', page, 22, ogg_crc(page))
    return data[:last] + bytes(page)


def build_tool(work):
    tool = os.path.join(work, 'tool', 'FmodMetadata.dll')
    src = os.path.join(ROOT, 'tools', 'fmod_metadata')
    newest = max(os.path.getmtime(os.path.join(src, f)) for f in os.listdir(src) if f.endswith(('.cs', '.csproj')))
    if not os.path.exists(tool) or os.path.getmtime(tool) < newest:
        subprocess.run(['dotnet', 'build', os.path.join(src, 'FmodMetadata.csproj'), '-c', 'Release', '-o',
                        os.path.dirname(tool), '--nologo', '--disable-build-servers'], check=True)
    return ['dotnet', tool]


# ------------------------------------------------------------------ programs (Spire360's compile_bank, adapted)

def controller_sources(raw, start=12, end=None):
    """CTRO follows its timeline/parameter-layout body in the RIFF: each controller's owner."""
    result, owner = {}, None
    for tag, s, e in chunks(raw, start, end):
        if tag in (b'TLNB', b'PMLB'):
            owner = str(uuid.UUID(bytes_le=raw[s:s + 16]))
        elif tag == b'CTRO' and owner:
            count, = struct.unpack_from('<H', raw, s)
            pos = s + 2
            if count & 0x8000:
                high, = struct.unpack_from('<H', raw, pos)
                count = (count & 0x7fff) | (high << 15)
                pos += 2
            count >>= 1
            if count:
                pos += 2
            for i in range(count):
                result[str(uuid.UUID(bytes_le=raw[pos + i * 16:pos + (i + 1) * 16]))] = owner
    return result


def x_seconds(x):
    return struct.unpack('<I', struct.pack('<f', x))[0] / 48000


def compile_bank(bank, sources, samples, version):
    g = bank['graph']
    data = lambda group: {k: v['data'] for k, v in g[group].items()}
    params, layouts = data('parameterNodes'), data('parameterLayoutNodes')
    timelines, curves = data('timelineNodes'), data('curveNodes')
    effects = g['effectNodes']
    names = {k: p['name'] for k, p in params.items()}
    program = {'parameters': {}, 'nodes': {}, 'buses': {}, 'events': {}}
    for p in params.values():
        d = {k: p[k] for k in ('minimum', 'maximum', 'defaultValue', 'seekSpeed', 'seekSpeedDown', 'labels') if p[k]}
        d.setdefault('minimum', 0)
        d.setdefault('maximum', 0)
        if p['type'] == 'FMOD_STUDIO_PARAMETER_AUTOMATIC_DISTANCE':
            d['auto'] = 'distance'
        elif p['type'] != 'FMOD_STUDIO_PARAMETER_GAME_CONTROLLED':
            d['auto'] = p['type'].removeprefix('FMOD_STUDIO_PARAMETER_AUTOMATIC_').lower()
        program['parameters'][p['name']] = d

    def conditions(evaluators):
        result, parameter = [], None
        for e in evaluators:
            if e['type'] == 'Type11':
                parameter = names[e['data']]
            elif e['type'] == 'Type20':
                result.append([parameter, *e['data']])
            elif e['type'] == 'Basic3':
                continue   # stopping(), below
            elif e['type'] not in ('Basic2', 'Type30'):
                raise ValueError('unsupported Studio condition ' + e['type'])
        return result

    def stopping(evaluators):
        """Studio's event condition "stopping". Basic3 has no data; all 40 of them (mostly the DLC's loops) are on
        transition regions that lie over a loop's body and lead to its "end" or "stop" marker, the tail. Read as no
        condition, those events ended as they started: the title's trailer had no sound (run 17)."""
        return any(e['type'] == 'Basic3' for e in evaluators)

    controllers = data('controllerNodes')

    def controls(owner):
        out = []
        for key, c in controllers.items():
            if c['propertyOwnerGuid'] != owner or c['propertyIndex'] not in (0, 1):
                continue
            source = sources.get(key)
            if source not in timelines and source not in layouts:
                continue
            param = names[layouts[source]['parameterGuid']] if source in layouts else ''
            points = [[p['x'] if param else x_seconds(p['x']), p['y'], p['shape'], p['type']]
                      for p in curves[c['curveGuid']]['curvePoints']]
            out.append({'property': c['propertyIndex'], 'parameter': param, 'points': points})
        return out

    modulators = data('modulatorNodes')

    def properties(owner):
        result = {'controls': controls(owner), 'mods': []}
        for m in modulators.values():
            if m['ownerGuid'] == owner and m['propertyIndex'] in (0, 1):
                result['mods'].append({'kind': m['type'], 'property': m['propertyIndex'], **m['subnode']})
        return {k: v for k, v in result.items() if v}

    def fades(entries):
        return {f['busGuid']: [[x_seconds(p['x']), p['y'], p['shape'], p['type']]
                               for p in curves[f['curveGuid']]['curvePoints']] for f in entries}

    for key, wrapper in g['instrumentNodes'].items():
        n, kind = wrapper['data'], wrapper['type'].replace('InstrumentNode', '').lower()
        b = n['instrumentBody']
        node = {'kind': kind, 'volume': b['volume'], 'pitch': b['pitch'], 'bus': b['routable']['baseGuid'],
                'loops': b['loopCount'], 'flags': b['flags'], 'chance': b['triggerChancePercent'],
                'delay': [b['triggerDelay']['min'] / 1000, b['triggerDelay']['max'] / 1000],
                'offset': b['leftTrimOffset'] / 48000, 'seek': b['initialSeekPosition'] / 48000,
                'seek_percent': b['initialSeekPercent'], 'conditions': conditions(b['evaluators']), **properties(key)}
        if kind == 'waveform' and n['waveformResourceGuid'] == ZERO:
            # an instrument whose audio file was taken out of the project: nothing to play
            node.update(kind='silence', duration=0)
        elif kind == 'waveform':
            s = samples.get(n['waveformResourceGuid'])
            if s is None:
                raise ValueError('%s: waveform %s has no sample' % (bank['file'], n['waveformResourceGuid']))
            node['sample'] = s
        elif kind in ('multi', 'scatterer'):
            p = n['playlistBody']
            node.update(mode=p['playMode'].split('_')[-1], entries=p['entries'])
            if kind == 'scatterer':
                node.update(spawn=[n['spawnTime']['minimum'], n['spawnTime']['maximum']],
                            polyphony=n['maximumSpawnPolyphony'], count=-1 if n['spawnCount'] == 33 else n['spawnCount'])
        elif kind == 'event':
            node['event'] = n['eventGuid']
            node['params'] = {names[p['parameterGuid']]: p['initialValue'] for p in n['eventParameterStubs']
                              if p['initialValue'] < 1e30}
        elif kind == 'silence':
            node['duration'] = n['duration'] / 1000
        elif kind == 'command':
            node.update(command=n['commandType'], target=names.get(n['targetGuid'], n['targetGuid']), value=n['value'])
        else:
            raise ValueError('unsupported Studio instrument ' + kind)
        defaults = dict(volume=0, pitch=0, bus=ZERO, loops=0, flags=0, chance=100, delay=[0, 0], offset=0, seek=0,
                        seek_percent=0, conditions=[])
        program['nodes'][key] = {k: v for k, v in node.items() if k not in defaults or v != defaults[k]}
    for key, b in data('busNodes').items():
        strip = b['busBody']['mixerStrip']
        bus = {'parent': b['routable']['baseGuid'], **properties(key)}
        if strip['volume']:
            bus['volume'] = strip['volume']
        if strip['pitch']:
            bus['pitch'] = strip['pitch']
        program['buses'][key] = bus

    def spatializer(master):
        """An event's 3D: [min, max, rolloff, pan blend, override] from its master track's spatializer, or None."""
        b = data('busNodes').get(master)
        if not b:
            return None
        for f in b['busBody']['preFaderEffects'] + b['busBody']['postFaderEffects']:
            en = effects.get(f)
            if not en or en['type'] != 'BuiltInEffectNode' or effect_type(en['data']['dspType'], version) != 'PAN':
                continue
            ps = en['data']['paramEffectBody']['parameters']
            as_int = lambda p: struct.unpack('<i', struct.pack('<f', p['floatValue']))[0]
            return {'min': ps[12]['floatValue'], 'max': ps[13]['floatValue'], 'rolloff': as_int(ps[11]),
                    'pan': ps[17]['floatValue'], 'override': bool(ps[23]['floatValue']) if len(ps) > 23 else False}
        return None

    transitions = data('transitionNodes')
    for key, e in data('eventNodes').items():
        t = timelines[e['timelineGuid']]
        markers = {m['baseGuid']: m for m in t['timelineNamedMarkers']}
        boxes = [{'id': b['guid'], 'at': b['startTime'] / 48000, 'length': b['length'] / 48000, 'locked': locked}
                 for locked, field in ((False, 'triggerBoxes'), (True, 'timeLockedTriggerBoxes')) for b in t[field]]
        trans = []
        for tr in transitions.values():
            if tr['destinationGuid'] not in markers:
                continue
            body = tr['transitionBody'] or {}
            trans.append({'at': tr['start'] / 48000, 'end': tr['end'] / 48000,
                          'to': markers[tr['destinationGuid']]['position'] / 48000,
                          'conditions': conditions(tr['evaluators']),
                          **({'on_stop': 1} if stopping(tr['evaluators']) else {}),
                          'chance': tr['transitionChancePercent'], 'quantization': tr['quantization'],
                          'lead_in': body.get('leadInLength', 0) / 48000,
                          'lead_out': body.get('leadOutLength', 0) / 48000,
                          'source_fades': fades(body.get('leadInCurves', [])),
                          'destination_fades': fades(body.get('leadOutCurves', [])),
                          'length': body.get('length', 0) / 48000,
                          'boxes': [{'id': b['guid'], 'at': b['startTime'] / 48000, 'length': b['length'] / 48000}
                                    for b in body.get('timeLockedTriggerBoxes', []) + body.get('triggeredTriggerBoxes', [])]})
        ev = {'bus': e['inputBusGuid'], 'master': e['masterTrackGuid'],
              'triggered': e['eventTriggeredInstruments'], 'boxes': boxes, 'transitions': trans,
              'parameters': [names[layouts[p]['parameterGuid']] for p in e['parameterLayouts']],
              'parameter_instruments': list(dict.fromkeys(i for p in e['parameterLayouts'] for i in layouts[p]['instruments'])),
              # tempo counts quarter notes; 'bar' is a bar in quarter notes (numerator low word, note value high)
              'tempos': [{'at': p['position'] / 48000, 'bpm': p['tempo'],
                          'bar': (p['timeSignature'] & 0xffffffff) * 4 / ((p['timeSignature'] >> 32) or 4)}
                         for p in t['timelineTempoMarkers']],
              'markers': [{'at': m['position'] / 48000, 'name': m.get('name', '')} for m in markers.values()],
              'end': max([0] + [b['at'] + b['length'] for b in boxes] + [m['position'] / 48000 for m in markers.values()]),
              'polyphony': e['maximumPolyphony'], 'cooldown': e['triggerCooldown'] / 1000,
              'min': e.get('minimumDistance', 1), 'max': e.get('maximumDistance', 20)}
        if e.get('snapshotGuid', ZERO) != ZERO:
            ev['snapshot'] = True
        s3d = spatializer(e['masterTrackGuid'])
        if s3d:
            ev['3d'] = s3d
        program['events'][key] = {k: v for k, v in ev.items() if v not in ([], {}, None)}
    return program


BUS_REFS = ('bus', 'parent', 'master')   # the program fields that name a bus (Impl/Fmod/FmodData.cs)


def bank_info(prog_out, banks, paths):
    """Per bank: its parameters (as its program has them) and whether the engine parses it when the game loads it."""
    progs = {b: json.load(open(os.path.join(prog_out, b + '.json'), encoding='utf-8')) for b in banks}
    owner = {}
    for b in banks:
        for bus in progs[b].get('buses') or {}:
            owner.setdefault(bus, b)

    def refs(o, out):
        if isinstance(o, dict):
            for k, v in o.items():
                if k in BUS_REFS and isinstance(v, str):
                    out.add(v)
                refs(v, out)
        elif isinstance(o, list):
            for v in o:
                refs(v, out)
    eager = set()
    for b in banks:
        named = set()
        for part in ('nodes', 'events', 'buses'):
            refs(progs[b].get(part), named)
        for bus in named - set(progs[b].get('buses') or {}):
            if bus in owner:
                eager.add(owner[bus])
    for bus, b in owner.items():
        if bus in paths:
            eager.add(b)
    return {b: {'parameters': progs[b].get('parameters') or {}, 'eager': b in eager} for b in banks}


def write_index(prog_out, banks, events, paths):
    index = {'version': 2, 'banks': banks, 'events': events, 'paths': paths,
             'bankInfo': bank_info(prog_out, banks, paths)}
    open(os.path.join(prog_out, 'index.json'), 'wb').write(json.dumps(index, separators=(',', ':')).encode())
    eager = [b for b, i in index['bankInfo'].items() if i['eager']]
    print('fmod: index.json: %d banks, parsed at load: %s' % (len(banks), ', '.join(eager)), flush=True)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--game')
    ap.add_argument('--out', required=True)
    ap.add_argument('--work', default=os.path.join(ROOT, 'work', 'fmod'))
    ap.add_argument('--index-only', action='store_true', help="index.json's bankInfo again from the programs in <out>/fmod")
    a = ap.parse_args()
    if a.index_only:
        prog_out = os.path.join(a.out, 'fmod')
        old = json.load(open(os.path.join(prog_out, 'index.json'), encoding='utf-8'))
        write_index(prog_out, old['banks'], old['events'], old['paths'])
        return
    if not a.game:
        ap.error('--game is needed')
    t0 = time.time()
    data_dir = next(os.path.join(a.game, d) for d in os.listdir(a.game) if d.endswith('_Data'))
    banks_dir = os.path.join(data_dir, 'StreamingAssets')
    os.makedirs(a.work, exist_ok=True)
    key = find_key(data_dir, banks_dir)
    print('fmod: FSB key %s' % ('found (%d characters)' % len(key) if key else 'none (not encrypted)'), flush=True)
    tool = build_tool(a.work)
    meta_path = os.path.join(a.work, 'metadata.json')
    bank_files = sorted(f for f in os.listdir(banks_dir) if f.endswith('.bank'))
    stamp = hashlib.sha256(b''.join(f.encode() + struct.pack('<Q', os.path.getsize(os.path.join(banks_dir, f)))
                                    for f in bank_files)).hexdigest()
    stamp_path = meta_path + '.stamp'
    if not os.path.exists(meta_path) or not os.path.exists(stamp_path) or open(stamp_path).read() != stamp:
        subprocess.run(tool + [banks_dir, meta_path], check=True)
        open(stamp_path, 'w').write(stamp)
    meta = json.load(open(meta_path, encoding='utf-8'))
    by_file = {b['file']: b for b in meta['banks']}

    # samples: every FSB decrypted and rebuilt; a waveform resource's guid -> its sample facts
    audio_out = os.path.join(a.out, 'audio')
    os.makedirs(audio_out, exist_ok=True)
    samples, written, total = {}, set(), 0
    for name in bank_files:
        bank = by_file.get(name)
        wav = bank['graph']['wavEntries'] if bank else {}
        if not wav:
            continue
        raw = open(os.path.join(banks_dir, name), 'rb').read()
        fsbs = []
        for tag, s, e in chunks(raw):
            if tag == b'SND ':
                fsb = find_fsb(raw, s, e, key)
                if fsb is None:
                    raise SystemExit('%s: a SND chunk without an FSB5' % name)
                fsbs.append(fsb)
        for fsb_index, fsb in enumerate(fsbs):
            infos = fsb_samples(fsb)
            h = hashlib.sha256(fsb).hexdigest()[:24]
            folder = os.path.join(a.work, 'samples', h)
            manifest = os.path.join(folder, 'files.json')
            if not os.path.exists(manifest):
                os.makedirs(folder, exist_ok=True)
                fsb_path = os.path.join(folder, 'bank.fsb')
                open(fsb_path, 'wb').write(fsb)
                subprocess.run(tool + ['--fsb', fsb_path, folder], check=True)
                os.remove(fsb_path)
            exported = {item['index']: os.path.join(folder, item['file']) for item in json.load(open(manifest))}
            for guid, w in wav.items():
                d = w['data']
                if d['soundBankIndex'] != fsb_index:
                    continue
                i = d['subsoundIndex']
                info = infos[i]
                src = exported[i]
                if not src.endswith('.ogg'):
                    raise SystemExit('%s: sample %d rebuilt as %s' % (name, i, src))
                payload = trim_ogg(open(src, 'rb').read(), info['frames'])
                clip = 'fmod_' + hashlib.sha256(payload).hexdigest()[:20]
                if clip not in written:
                    dst = os.path.join(audio_out, clip + '.ogg')
                    if not os.path.exists(dst) or os.path.getsize(dst) != len(payload):
                        open(dst, 'wb').write(payload)
                    written.add(clip)
                    total += len(payload)
                s = {'path': clip, 'frames': info['frames'], 'rate': info['rate'], 'channels': info['channels']}
                if info['loop_end'] and (info['loop_start'] or info['loop_end'] < info['frames']):
                    s.update(loop_start=info['loop_start'], loop_end=info['loop_end'])
                if d['loadingMode'].endswith('StreamFromDisk'):
                    s['stream'] = True
                samples[guid] = s
        print('fmod: %s: %d samples' % (name, len(wav)), flush=True)

    # programs
    prog_out = os.path.join(a.out, 'fmod')
    os.makedirs(prog_out, exist_ok=True)
    events, banks, size = {}, [], 0
    for name in bank_files:
        bank = by_file.get(name)
        if not bank or (not bank['graph']['eventNodes'] and not bank['graph']['busNodes']):
            continue
        raw = open(os.path.join(banks_dir, name), 'rb').read()
        program = compile_bank(bank, controller_sources(raw), samples, bank['version'])
        stem = name[:-5]
        body = json.dumps(program, separators=(',', ':')).encode()
        open(os.path.join(prog_out, stem + '.json'), 'wb').write(body)
        size += len(body)
        banks.append(stem)
        for guid in bank['graph']['eventNodes']:
            events.setdefault(guid, stem)
    write_index(prog_out, banks, events, meta['paths'])
    print('fmod: %d samples (%.0f MB) in %s, %d programs (%.1f MB), %d events, %.0f s'
          % (len(written), total / 1e6, audio_out, len(banks), size / 1e6, len(events), time.time() - t0), flush=True)


if __name__ == '__main__':
    main()
