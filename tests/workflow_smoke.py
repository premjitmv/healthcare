#!/usr/bin/env python3
"""Exercise the deployed workflow using Keycloak's authorization-code flow with PKCE."""
import argparse
import base64
import concurrent.futures
from contextlib import contextmanager
import hashlib
import http.cookiejar
import json
import os
import secrets
import subprocess
import time
import uuid
from html.parser import HTMLParser
from urllib.error import HTTPError
from urllib.parse import parse_qs, urlencode, urlparse
from urllib.request import HTTPCookieProcessor, HTTPRedirectHandler, Request, build_opener, urlopen

BASE = os.getenv("WORKFLOW_URL", "http://localhost:8088")
OIDC = os.getenv("OIDC_URL", "http://localhost:8180") + "/realms/healthcare/protocol/openid-connect"


class LoginForm(HTMLParser):
    action = ""

    def handle_starttag(self, tag, attrs):
        attrs = dict(attrs)
        if tag == "form" and attrs.get("id") == "kc-form-login":
            self.action = attrs["action"]


class StopCallback(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        if newurl.startswith(BASE + "/?"):
            return None
        return super().redirect_request(req, fp, code, msg, headers, newurl)


def token(username):
    verifier = secrets.token_urlsafe(48)
    challenge = base64.urlsafe_b64encode(hashlib.sha256(verifier.encode()).digest()).decode().rstrip("=")
    state = secrets.token_urlsafe(16)
    # Browsers treat localhost as trustworthy and send Keycloak secure cookies there.
    secure_protocols = ("https", "wss", "http") if urlparse(OIDC).hostname in ("localhost", "127.0.0.1") else ("https", "wss")
    cookies = http.cookiejar.CookieJar(http.cookiejar.DefaultCookiePolicy(secure_protocols=secure_protocols))
    opener = build_opener(StopCallback(), HTTPCookieProcessor(cookies))
    redirect = BASE + "/"
    auth = {
        "client_id": "healthcare-portal", "redirect_uri": redirect, "response_type": "code",
        "scope": "openid", "state": state, "code_challenge": challenge, "code_challenge_method": "S256",
    }
    with opener.open(OIDC + "/auth?" + urlencode(auth), timeout=15) as response:
        form = LoginForm()
        form.feed(response.read().decode())
    assert form.action, "Keycloak login form unavailable"
    credentials = urlencode({"username": username, "password": "local-demo-only"}).encode()
    try:
        opener.open(form.action, credentials, timeout=15)
    except HTTPError as callback:
        location = callback.headers.get("Location", "")
        assert callback.code in (302, 303) and location.startswith(redirect), "Keycloak did not return an authorization code"
        query = parse_qs(urlparse(location).query)
    else:
        raise AssertionError("Expected a redirect from Keycloak")
    assert query["state"][0] == state
    exchange = urlencode({
        "client_id": "healthcare-portal", "code": query["code"][0], "grant_type": "authorization_code",
        "redirect_uri": redirect, "code_verifier": verifier,
    }).encode()
    with opener.open(OIDC + "/token", exchange, timeout=15) as response:
        return json.load(response)["access_token"]


def api(path, bearer=None, data=None, key=None):
    body = None if data is None else json.dumps(data).encode()
    headers = {} if bearer is None else {"Authorization": "Bearer " + bearer}
    if body is not None:
        headers.update({"Content-Type": "application/json", "Idempotency-Key": key or str(uuid.uuid4())})
    try:
        with urlopen(Request(BASE + path, data=body, headers=headers), timeout=15) as response:
            return response.status, json.load(response)
    except HTTPError as failure:
        return failure.code, failure.read().decode()


def wait_for(path, bearer, revision=None):
    for _ in range(80):
        status, data = api(path, bearer)
        if status == 200 and (revision is None or data["revision"] >= revision):
            return data
        if status not in (200, 404, 502, 503):
            raise AssertionError((path, status, data))
        time.sleep(0.25)
    raise AssertionError(f"Projection did not catch up at {path}: {status}")


@contextmanager
def compose_simulator_outage():
    subprocess.run(["docker", "compose", "stop", "simulator"], check=True)
    try:
        yield
    finally:
        subprocess.run(["docker", "compose", "start", "simulator"], check=True)


def main(simulator_outage=None):
    design = token("demo")
    registrar = token("registrar")
    outsider = token("outside")
    biller = token("biller")
    case = str(uuid.uuid4())

    def path(phase, action=None):
        return f"/api/{phase}/cases/{case}" + (f"/{action}" if action else "")

    def command(phase, action, data=None, *, expected=200, bearer=design, key=None):
        status, result = api(path(phase, action), bearer, data or {}, key)
        assert status == expected, (action, status, result)
        return result

    assert api(path("access"))[0] == 401
    key = str(uuid.uuid4())
    registered = command("access", "register", {"value": "SYN-SMOKE"}, key=key, bearer=registrar)
    assert command("access", "register", {"value": "SYN-SMOKE"}, key=key, bearer=registrar) == registered
    command("access", "register", {"value": "SYN-OTHER"}, key=key, bearer=registrar, expected=409)
    assert api(path("access"), outsider)[0] == 404
    assert api(path("clinical"), registrar)[0] == 403
    command("access", "schedule", {"when": "2030-05-01T09:00:00Z"})
    command("access", "coverage", {"value": "SYN-INACTIVE"})
    assert command("access", "verify")["journey"]["state"] == "Ineligible"
    command("access", "coverage", {"value": "SYN-AUTH"})
    eligible = command("access", "verify")
    wait_for(path("clinical"), design, eligible["revision"])
    command("clinical", "encounter", expected=409)
    authorized = command("access", "authorize")
    wait_for(path("clinical"), design, authorized["revision"])
    command("clinical", "encounter")
    command("clinical", "complete", expected=409)
    command("clinical", "condition", {"value": "Synthetic diagnosis"})
    command("clinical", "procedure", {"value": "Synthetic procedure"})
    completed = command("clinical", "complete")
    wait_for(path("revenue"), design, completed["revision"])
    command("revenue", "code", {"value": "SYN-002"})
    command("revenue", "charge", {"amount": 100})
    command("revenue", "draft")
    command("revenue", "validate")
    command("revenue", "submit")
    command("revenue", "acknowledge")
    if simulator_outage:
        adjudication_key = str(uuid.uuid4())
        with simulator_outage():
            command("revenue", "adjudicate", key=adjudication_key, expected=503)
            assert api(path("revenue"), design)[1]["journey"]["state"] == "Accepted"
        for _ in range(40):
            status, denied = api(path("revenue", "adjudicate"), design, {}, adjudication_key)
            if status == 200:
                break
            assert status == 503, (status, denied)
            time.sleep(0.5)
        else:
            raise AssertionError("Payer adjudication did not recover after simulator restart")
        print("PASS: payer outage retained claim state and the same command recovered.")
    else:
        denied = command("revenue", "adjudicate")
    assert denied["journey"]["state"] == "Denied"
    assert command("revenue", "advise")["journey"]["advisory"]["status"] == "Pending"
    command("revenue", "approve", bearer=biller, expected=403)
    assert command("revenue", "approve")["journey"]["state"] == "Denied"
    command("revenue", "correct", {"value": "SYN-001"})
    for action in ("validate", "submit", "acknowledge", "adjudicate", "remit"):
        command("revenue", action)
    with concurrent.futures.ThreadPoolExecutor(max_workers=2) as workers:
        postings = list(workers.map(lambda _: api(path("revenue", "post"), design, {}), range(2)))
    assert sorted(status for status, _ in postings) == [200, 409], postings
    final = command("revenue", "reconcile")
    assert final["journey"]["state"] == "Reconciled"
    assert final["journey"]["ledger"] == [
        {"attempt": 2, "billed": 100, "payment": 70, "adjustment": 15, "patientBalance": 15}
    ]
    assert final["correlationId"] == case
    assert wait_for(f"/fhir/Patient/{case}", design)["resourceType"] == "Patient"
    assert wait_for(f"/fhir/Encounter/{case}", design)["status"] == "finished"
    assert wait_for(f"/fhir/Coverage/{case}", design)["status"] == "active"
    assert wait_for(f"/fhir/Claim/{case}-2", design)["total"]["value"] == 100
    assert wait_for(f"/fhir/ClaimResponse/{case}-2", design)["disposition"] == "Synthetic payment approved"
    print(f"PASS: denied and corrected claim reconciled, duplicate posting prevented, role checks and FHIR verified. Case {case}")


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("--compose-faults", action="store_true", help="Stop and restart the local Compose simulator.")
    flags = parser.parse_args()
    main(compose_simulator_outage if flags.compose_faults else None)
