"""End-to-end tests against the real service. Build first: dotnet build src -c Release"""
import json
import os
import socket
import subprocess
import time
import urllib.error
import urllib.request
from datetime import datetime, timedelta, timezone
from pathlib import Path

import pytest

DLL = Path(__file__).parents[1] / "src/bin/Release/net10.0/LlmWatch.dll"
KEY = "test-key"


class Service:
    def __init__(self, folder, **env):
        with socket.socket() as s:
            s.bind(("127.0.0.1", 0))
            self.url = f"http://127.0.0.1:{s.getsockname()[1]}"
        settings = {"ASPNETCORE_URLS": self.url, "DataFolder": str(folder), "ApiKey": KEY, "EvaluateSeconds": "1"}
        self.process = subprocess.Popen(["dotnet", str(DLL)], cwd=DLL.parent, env={**os.environ, **settings, **env}, stdout=subprocess.DEVNULL)
        for _ in range(100):
            try:
                self.call("/health")
                return
            except urllib.error.URLError:
                time.sleep(0.1)
        raise RuntimeError("the service did not start")

    def call(self, path, body=None, key=KEY, post=False):
        data = json.dumps(body or {}).encode() if body is not None or post else None
        r = urllib.request.Request(self.url + path, data, {"Content-Type": "application/json", "X-Api-Key": key})
        try:
            with urllib.request.urlopen(r) as resp:
                return resp.status, json.loads(resp.read() or b"null")
        except urllib.error.HTTPError as e:
            return e.code, json.loads(e.read() or b"null")

    def send(self, n, minutes_ago=5, **changes):
        at = (datetime.now(timezone.utc) - timedelta(minutes=minutes_ago)).isoformat()
        for _ in range(n):
            assert self.call("/api/traces", {**trace(), "at": at, **changes})[0] == 201

    def incident(self, rule, wait=6):
        for _ in range(wait * 5):
            for i in self.call("/api/incidents")[1]:
                if i["rule"] == rule:
                    return i
            time.sleep(0.2)

    def stop(self):
        self.process.terminate()
        self.process.wait()


def trace(**changes):
    return {"app": "a", "model": "m", "outcome": "answered", "latencyMs": 100, "tokensIn": 10, "tokensOut": 5,
            "costUsd": 0.01, "retrievalScore": 1.0, **changes}


@pytest.fixture
def service(tmp_path):
    s = Service(tmp_path)
    yield s
    s.stop()


def test_writes_need_the_key(service):
    assert service.call("/api/traces", trace(), key="wrong")[0] == 401


def test_writes_are_refused_when_no_key_is_configured(tmp_path):
    s = Service(tmp_path, ApiKey="")
    try:
        assert s.call("/api/traces", trace(), key="")[0] == 401
    finally:
        s.stop()


def test_bad_input_is_explained(service):
    status, body = service.call("/api/traces", trace(outcome="great", tokensIn=-1))
    assert status == 400 and len(body["errors"]) == 2


def test_retrying_the_same_trace_does_not_count_twice(service):
    assert service.call("/api/traces", trace(traceId="t1"))[0] == 201
    assert service.call("/api/traces", trace(traceId="t1"))[1]["duplicate"] is True
    assert service.call("/api/summary")[1]["current"]["requests"] == 1


def test_kpis(service):
    for ms in range(100, 1100, 100):
        service.send(1, latencyMs=ms)
    service.send(2, outcome="ungrounded")
    k = service.call("/api/summary")[1]["current"]
    assert (k["requests"], k["groundedRate"], k["p50Ms"], k["p95Ms"], k["costUsd"]) == (12, 0.8333, 400, 1000, 0.12)


def test_healthy_traffic_opens_nothing(service):
    service.send(40)
    assert service.incident("error-rate", wait=3) is None
    assert service.call("/api/incidents")[1] == []


def test_incident_life_cycle_and_restart(tmp_path):
    s = Service(tmp_path)
    s.send(18)
    s.send(4, outcome="model_error")
    i = s.incident("error-rate")
    assert i["severity"] == "high" and i["status"] == "open"
    assert s.call(f"/api/incidents/{i['id']}/acknowledge", post=True)[1]["status"] == "acknowledged"
    assert s.call(f"/api/incidents/{i['id']}/acknowledge", post=True)[0] == 409
    assert s.call(f"/api/incidents/{i['id']}/resolve", {"rootCause": "", "fix": "x"})[0] == 400
    time.sleep(1.5)  # still breaching: must not open a second incident
    assert len(s.call("/api/incidents")[1]) == 1
    assert s.call(f"/api/incidents/{i['id']}/resolve", {"rootCause": "quota", "fix": "raised it"})[1]["status"] == "resolved"
    s.stop()
    s = Service(tmp_path, EvaluateSeconds="3600")  # data survives a restart
    try:
        assert s.call("/api/summary")[1]["current"]["requests"] == 22
        assert any(x["rootCause"] == "quota" for x in s.call("/api/incidents")[1])
    finally:
        s.stop()


def test_token_growth(service):
    service.send(20, minutes_ago=600, tokensIn=1000)
    service.send(20, tokensIn=3000)
    assert "3.0 times" in service.incident("token-usage")["summary"]


def test_drift(service):
    for n in range(100):
        service.send(1, minutes_ago=3 * 1440, retrievalScore=1 + n / 1000)
        service.send(1, minutes_ago=120, retrievalScore=0.7 + n / 1000)
    assert service.call("/api/summary")[1]["drift"] > 0.25
    assert service.incident("drift")


def test_demo_is_read_only_and_leaves_real_data_alone(tmp_path):
    real = tmp_path / "traces.jsonl"
    real.write_text("keep me")
    s = Service(tmp_path, Demo="true", ApiKey="")
    try:
        assert s.call("/api/summary")[1]["demo"] is True
        assert s.incident("grounding") and s.incident("drift")
        assert s.call("/api/incidents/INC-0001/acknowledge", post=True)[0] == 401
        assert real.read_text() == "keep me"
    finally:
        s.stop()
