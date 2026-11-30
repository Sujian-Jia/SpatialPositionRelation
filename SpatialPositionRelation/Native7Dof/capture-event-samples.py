"""Capture native 20 ms samples with the Windows Player SPR/1 audit mode."""
import argparse
import base64
import csv
import hashlib
import json
import math
from pathlib import Path
import socket
import subprocess
import time
from uuid import uuid4


CAMERAS = ("CRDS-PORT", "TV-DOCK-WIDE", "TV-DOCK-NARROW")
# Event instants are read from the freshly verified original CLI/DLL session.
def capture_stages(events, all_phases):
    def boundary(index):
        event_ms = round(events[index] * 1000)
        return (event_ms // 20) * 20, event_ms

    lock, lock_event = boundary(4)
    release, release_event = boundary(5)
    stages = (
        ("搬运", 25000, None),
        ("锁紧前", lock, lock_event),
        ("锁紧后", lock + 20, lock_event),
        ("分离前", release, release_event),
        ("分离后", release + 20, release_event),
    )
    if not all_phases:
        return stages
    tool, tool_event = boundary(0)
    grab, grab_event = boundary(1)
    second_contact, contact_event = boundary(2)
    return (
        ("接近", 3000, None),
        ("工具接触后", tool + 20, tool_event),
        ("抓捕后", grab + 20, grab_event),
        stages[0],
        ("端口二次接触后", second_contact + 20, contact_event),
        *stages[1:],
        ("80 秒终态", 80000, None),
    )


def run(dist, reference, evidence, build_manifest, keyframes):
    evidence.mkdir(parents=True, exist_ok=True)
    version = (build_manifest or dist / "BUILD_VERSION.txt").read_text(encoding="utf-8-sig")
    manifest = dict(line.split("=", 1) for line in version.splitlines() if "=" in line)
    exe = dist / "Unity/SpatialUnity.exe"
    config_file = dist / "config/default_config.json"
    for expected, file in (("UnitySHA256", exe), ("DefaultConfigSHA256", config_file)):
        assert hashlib.sha256(file.read_bytes()).hexdigest().upper() == manifest[expected], file
    (evidence / "BUILD_VERSION.txt").write_text(version, encoding="utf-8")
    with reference.open(encoding="utf-8-sig", newline="") as stream:
        baseline = {round(float(row["t"]) * 1000): row for row in csv.DictReader(stream)}
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        port = probe.getsockname()[1]
    token = uuid4().hex
    config = json.loads(config_file.read_text(encoding="utf-8-sig"))
    config.update(protocol="SPR/1", type="state", seq=0, demoRunId=1,
                  demoDocking=False, dynamicsSpeed=1, displaySensorIds=[])
    config["orbit"]["timeScale"] = 0
    process = subprocess.Popen([
        str(exe), "-batchmode", "-popupwindow", "-screen-width", "400", "-screen-height", "300",
        "-spatialPort", str(port), "-spatialToken", token, "-spatialAuditSensors",
        "-spatialAuditStopSteps", ",".join(str(sample) for _, sample, _ in keyframes),
        "-logFile", str(evidence / "player.log"),
    ], cwd=exe.parent, stdout=subprocess.DEVNULL)
    records = []
    frame_seq = 10000
    first_forecast = None

    def save(name, data):
        (evidence / name).write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")

    def sample_ms(message):
        return round(message["dynamics"]["timeSec"] * 1000)

    try:
        startup_deadline = time.monotonic() + 60
        while True:
            try:
                connection = socket.create_connection(("127.0.0.1", port), timeout=1)
                break
            except OSError:
                if process.poll() is not None or time.monotonic() >= startup_deadline:
                    raise
                time.sleep(0.15)
        connection.settimeout(20)
        with connection, connection.makefile("rb") as reader, (evidence / "timing.jsonl").open("w", encoding="utf-8") as trace:
            def send(message):
                connection.sendall((json.dumps(message, ensure_ascii=False) + "\n").encode("utf-8"))

            def log(message):
                trace.write(json.dumps(message, ensure_ascii=False) + "\n")
                trace.flush()

            def receive(predicate):
                nonlocal first_forecast
                deadline = time.monotonic() + 120
                for line in reader:
                    message = json.loads(line)
                    assert message["type"] != "error" and not message.get("dynamicsError"), message
                    if (message["type"] == "telemetry" and message["demoRunId"] > len(keyframes)
                            and first_forecast is None and message["demoDocking"]):
                        sensors = message["sensors"]
                        if len(sensors) == 6 and all(s["trajectoryForecastComplete"] and s["trajectoryForecastThroughSec"] == 80 for s in sensors):
                            first_forecast = message
                            save("首帧完整预报.json", message)
                    if predicate(message):
                        return message
                    assert time.monotonic() < deadline, "No matching SPR/1 message"
                raise EOFError("Player disconnected")

            def send_state(**fields):
                config.update(fields)
                config["seq"] += 1
                send(config)

            def telemetry(predicate=lambda message: True):
                result = receive(lambda m: m["type"] == "telemetry" and m["stateSeq"] == config["seq"] and predicate(m))
                log(dict(seq=config["seq"], run=config["demoRunId"], playing=result["demoDocking"], sampleMs=sample_ms(result)))
                return result

            def apply(**fields):
                send_state(**fields)
                return telemetry()

            ready = receive(lambda m: m["type"] == "ready")
            assert ready["instanceToken"] == token
            manual = dict(manualSolarDiagnostic=True, manualSolarRole="target")
            zero = apply(**manual, solarArrayDeg=0)
            ninety = apply(**manual, solarArrayDeg=90)
            assert sample_ms(zero) == sample_ms(ninety) == 0
            assert zero["dynamics"] == ninety["dynamics"], "Manual solar changed native state"
            wings_by_angle = [[w for w in sample["wings"] if w["role"] == "target"] for sample in (zero, ninety)]
            assert len(wings_by_angle[0]) == len(wings_by_angle[1]) == 2
            metrics = []
            for first, last in zip(*wings_by_angle):
                assert first["hinge"] == last["hinge"] and first["manual"] and last["manual"]
                assert first["angleDeg"] == 0 and last["angleDeg"] == 90
                axis_movement = math.dist([first["axisWorld"][k] for k in "xyz"], [last["axisWorld"][k] for k in "xyz"])
                normal_dot = sum(first["faceNormalWorld"][k] * last["faceNormalWorld"][k] for k in "xyz")
                assert axis_movement < 1e-5 and abs(normal_dot) < 1e-4, (axis_movement, normal_dot)
                metrics.append(dict(hinge=first["hinge"], axisChange=axis_movement, normalDot=normal_dot))
            save("帆板0至90度报文.json", dict(zero=zero, ninety=ninety, checks=metrics))
            print("PASS manual solar 0 and 90 degrees", metrics, flush=True)
            for run_id, (label, wanted, event) in enumerate(keyframes, start=1):
                apply(demoRunId=run_id, manualSolarDiagnostic=False, solarArrayDeg=0,
                      demoDocking=False, dynamicsSpeed=16)
                send_state(demoDocking=True)
                ceiling = telemetry(lambda m: sample_ms(m) >= wanted)
                assert sample_ms(ceiling) == wanted, (label, wanted, sample_ms(ceiling))
                latest = apply(demoDocking=False)
                assert sample_ms(latest) == wanted and not latest["demoDocking"], (label, wanted)
                native = latest["dynamics"]
                row = baseline[wanted]
                assert native["mode"] == int(row["mode"]), (wanted, native["mode"], row["mode"])
                for key, offset in (("stationCenter", 0), ("visitorCenter", 32)):
                    actual_xyz = [native[key]["position"][axis] for axis in "xyz"]
                    expected_xyz = [float(row[f"q{offset + i}"]) * sign for i, sign in enumerate((1, 1, -1))]
                    assert math.dist(actual_xyz, expected_xyz) < 2e-6, (label, key)
                result = dict(label=label, sampleMs=wanted, eventMs=event, telemetry=latest, captures={})
                for identifier in CAMERAS:
                    frame_seq += 1
                    send(dict(protocol="SPR/1", type="captureSensor", seq=frame_seq, sensorId=identifier))
                    received = receive(lambda m: m["type"] == "sensorFrame" and m["seq"] == frame_seq)
                    assert received["sensorId"] == identifier and not received.get("error"), received
                    coverage = received["opticalCoverage"]
                    assert round(coverage["nativeTimeSec"] * 1000) == wanted, (label, identifier, coverage["nativeTimeSec"])
                    assert coverage["rays"] == 441 == coverage["noHit"] + coverage["unidentified"] + sum(hit["rays"] for hit in coverage["firstHits"]), coverage
                    filename = f"{wanted}-{identifier}.png"
                    picture = base64.b64decode(received.pop("pngBase64"), validate=True)
                    assert picture.startswith(b"\x89PNG\r\n\x1a\n")
                    (evidence / filename).write_bytes(picture)
                    result["captures"][identifier] = dict(file=filename, sha256=hashlib.sha256(picture).hexdigest(), response=received)
                records.append(result)
                save("keyframes.json", records)
                print(f"PASS {label} {wanted / 1000:.2f} s, native mode {native['mode']}, three sensor PNGs", flush=True)

            # A continuous 1x replay measures the normal forecast budget and terminal state.
            apply(demoRunId=config["demoRunId"] + 1, demoDocking=False, dynamicsSpeed=1)
            first_forecast = None
            send_state(demoDocking=True)
            final = telemetry(lambda m: sample_ms(m) == 80000)
            assert first_forecast is not None and first_forecast["demoRunId"] == final["demoRunId"]
            save("80秒终态报文.json", final)
            print("PASS full forecasts through 80 at", first_forecast["dynamics"]["timeSec"], "s", flush=True)
            send(dict(protocol="SPR/1", type="shutdown", instanceToken=token))
            assert process.wait(15) == 0
    finally:
        if process.poll() is None:
            process.terminate()
            process.wait(10)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("dist", type=Path)
    parser.add_argument("native_csv", type=Path)
    parser.add_argument("evidence", type=Path)
    parser.add_argument("--build-manifest", type=Path, help="Build summary for the staged single-file payload")
    parser.add_argument("--all-phases", action="store_true", help="Capture approach through the 80-second endpoint")
    parser.add_argument("--native-verification", type=Path, help="Native CLI/DLL verification (defaults beside CSV)")
    args = parser.parse_args()
    verification = args.native_verification or args.native_csv.with_name("regression.json")
    events = json.loads(verification.read_text(encoding="utf-8"))["session"]["events"]
    run(args.dist.resolve(), args.native_csv.resolve(), args.evidence.resolve(), args.build_manifest,
        capture_stages(events, args.all_phases))
