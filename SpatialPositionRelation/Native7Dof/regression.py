from pathlib import Path
import csv
import ctypes as c
from itertools import zip_longest
import json
import math
import re
import sys

build = Path(sys.argv[1]).resolve()

def rows(path):
    with path.open(encoding='utf-8-sig', newline='') as stream:
        for row in csv.DictReader(stream):
            yield {key: float(value) for key, value in row.items()}

def compare_cli(scenario, count):
    maximum = {}
    for index, (actual, expected) in enumerate(zip_longest(
            rows(build / f'{scenario}-overlay.csv'), rows(build / f'{scenario}-original.csv'))):
        assert actual and expected, (scenario, index, 'frame count')
        assert abs(actual['t'] - expected['t']) < 1e-9 and actual['mode'] == expected['mode'], (scenario, index, actual['mode'], expected['mode'])
        for field in actual:
            delta = abs(actual[field] - expected[field])
            assert math.isfinite(delta), (scenario, index, field)
            maximum[field] = max(maximum.get(field, 0), delta)
    assert index + 1 == count
    return dict(sorted(maximum.items(), key=lambda field: -field[1]))

class Frame(c.Structure):
    _fields_ = [('time', c.c_double), ('mode', c.c_double), ('q', c.c_double * 39), ('u', c.c_double * 37),
                ('station', c.c_double * 7), ('visitor', c.c_double * 7),
                ('station_vel', c.c_double * 3), ('visitor_vel', c.c_double * 3),
                ('joints', c.c_double * 49), ('tool', c.c_double * 7), ('grapple', c.c_double * 3),
                ('port_distance', c.c_double), ('center_distance', c.c_double),
                ('gap', c.c_double), ('tool_distance', c.c_double), ('events', c.c_double * 6), ('lock_request_setting', c.c_double)]

def compare_session():
    lib = c.CDLL(str(build / 'mingw/libSpatialNative7Dof.dll'))
    lib.Spr7_Create.restype = c.c_void_p
    lib.Spr7_Clone.argtypes = [c.c_void_p]
    lib.Spr7_Clone.restype = c.c_void_p
    lib.Spr7_Advance.argtypes = [c.c_void_p, c.c_int32]
    lib.Spr7_Read.argtypes = [c.c_void_p, c.POINTER(Frame), c.c_int32]
    lib.Spr7_Destroy.argtypes = [c.c_void_p]
    lib.Spr7_Destroy.restype = None
    assert lib.Spr7_Abi() == 1
    session = lib.Spr7_Create()
    assert session
    frame = Frame()
    maximum = dict(q=0., u=0., tool=0., ports=0., gap=0.)
    events = []
    mode_drift = []
    closure = dict(port_position=0., port_speed=0., center_speed_difference=0.)
    original_closure = dict.fromkeys(closure, 0.)
    snapshots = {}
    fork = None
    fork_frame = Frame()
    fork_matches = 0
    preadvanced = False
    native_log = (build / 'arm-original.log').read_bytes()
    native_log = native_log.decode('utf-16' if native_log.startswith(b'\xff\xfe') else 'utf-8-sig')
    native_events = {name: float(value) for name, value in re.findall(r'(\w+)=(-?[\d.]+)', native_log)}
    # Fork at the sample immediately before native capture, partway into that step batch.
    capture_sample = math.floor(native_events['firstArmCapture'] / .02)
    mid_batch = min(7, max(1, round(native_events['firstArmCapture'] / .001) - capture_sample * 20 - 1))
    assert lib.Spr7_Advance(session, 0) == -1
    try:
        for index, expected in enumerate(rows(build / 'arm-original.csv')):
            if index and not preadvanced:
                # Variable batch sizes exercise paused / resumed scheduling at a sample boundary.
                steps = 0
                while steps < 20:
                    count = lib.Spr7_Advance(session, index % 29 + 1)
                    assert count > 0
                    steps += count
                assert steps == 20
            preadvanced = False
            assert lib.Spr7_Read(session, c.byref(frame), c.sizeof(frame)) == 0
            if index == capture_sample:
                assert lib.Spr7_Advance(session, mid_batch) == mid_batch
                fork = lib.Spr7_Clone(session)
                assert fork and lib.Spr7_Read(fork, c.byref(fork_frame), c.sizeof(fork_frame)) == -1
                # Run only the fork first. Advancing it must leave the original at the same partial step.
                assert lib.Spr7_Advance(fork, 20) == 20 - mid_batch
                assert lib.Spr7_Read(session, c.byref(fork_frame), c.sizeof(fork_frame)) == -1
                assert lib.Spr7_Advance(session, 20) == 20 - mid_batch
                assert lib.Spr7_Read(session, c.byref(fork_frame), c.sizeof(fork_frame)) == 0
                preadvanced = True
            if index > capture_sample:
                if index > capture_sample + 1:
                    assert lib.Spr7_Advance(fork, 20) == 20
                assert lib.Spr7_Read(fork, c.byref(fork_frame), c.sizeof(fork_frame)) == 0
                assert bytes(fork_frame) == bytes(frame), ('clone diverged', index)
                fork_matches += 1
            assert abs(frame.time - expected['t']) < 1e-9
            if frame.mode != expected['mode']:
                mode_drift.append([index, frame.mode, expected['mode']])
            for field, sampled, ref in [
                ('q', frame.q, [expected[f'q{i}'] for i in range(39)]),
                ('u', frame.u, [expected[f'u{i}'] for i in range(37)]),
                ('tool', frame.tool[:3], [expected[f'tool_{axis}'] for axis in 'xyz']),
                ('ports', frame.station[:3] + frame.visitor[:3], [expected[f'ref_{craft}_{axis}'] for craft in ('station', 'visitor') for axis in 'xyz']),
                ('gap', [frame.gap], [expected['gap']]),
            ]:
                delta = max(abs(x - y) for x, y in zip(sampled, ref))
                assert math.isfinite(delta)
                maximum[field] = max(maximum[field], delta)
            if frame.mode == 2:
                closure['port_position'] = max(closure['port_position'], math.dist(frame.station[:3], frame.visitor[:3]))
                closure['port_speed'] = max(closure['port_speed'], math.dist(frame.station_vel, frame.visitor_vel))
                closure['center_speed_difference'] = max(closure['center_speed_difference'], math.dist(frame.u[:3], frame.u[31:34]))
                original_closure['port_position'] = max(original_closure['port_position'], expected['port_position_error'])
                original_closure['port_speed'] = max(original_closure['port_speed'], expected['port_speed'])
                original_closure['center_speed_difference'] = max(original_closure['center_speed_difference'],
                    math.dist([expected[f'u{i}'] for i in range(3)], [expected[f'u{i}'] for i in range(31, 34)]))
            if list(frame.events) != events:
                events = list(frame.events)
                snapshots[str(frame.time)] = dict(events=events, mode=frame.mode, tool=list(frame.tool), joints=list(frame.q[7:14]), port_distance=frame.port_distance)
        assert index + 1 == 4001 and lib.Spr7_Advance(session, 20) == 0
        assert fork_matches == index - capture_sample
        assert lib.Spr7_Advance(fork, 20) == 0
    finally:
        if fork:
            lib.Spr7_Destroy(fork)
        lib.Spr7_Destroy(session)
    return dict(clone_bit_identical_frames=fork_matches, frames=index+1, maximum=maximum, events=events, mode_drift=mode_drift, closure=closure, original_closure=original_closure, native_events=native_events, snapshots=snapshots)

report = {'session': compare_session()}
for scenario, count in [('arm', 4001), ('station', 1801)]:
    report[scenario] = compare_cli(scenario, count)
(build / 'regression.json').write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
assert not report['session']['mode_drift'], report['session']['mode_drift']
assert all(delta < 1e-8 for delta in report['session']['maximum'].values())
session = report['session']
events = session['events']
original = session['native_events']
for i, name in [(0, 'armFirstContact'), (1, 'firstArmCapture'), (2, 'stationFirstContact'),
                (4, 'stationLock'), (5, 'release')]:
    assert abs(events[i] - original[name]) < 1e-8, (name, events[i], original[name])
assert original['lockSignalTime'] <= events[3] <= events[4]
closure = session['closure']
assert closure['port_position'] < 1e-12 and closure['port_speed'] < 1e-12
for name, expected in session['original_closure'].items():
    assert abs(closure[name] - expected) < 1e-8, (name, closure[name], expected)
assert all(delta < 1e-7 for scenario in ('arm', 'station') for delta in report[scenario].values())
print(json.dumps({key: (value if key == 'session' else dict(list(value.items())[:8])) for key, value in report.items() if key != 'session'} | {key: value for key, value in report['session'].items() if key != 'snapshots'}, indent=2))


