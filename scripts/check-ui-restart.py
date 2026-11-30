"""Offline regression: real backend restarts, one browser profile, both frontends.
Build DesktopShell with -c Release -p:SmokeTest=true first. Requires Python
Playwright and Edge. The native shell token is passed only to the fixture origin.
"""
import contextlib
import json
from pathlib import Path
import subprocess
import tempfile

from playwright.sync_api import sync_playwright

ROOT = Path(__file__).resolve().parents[1]
DLL = ROOT / "bin/Release/net9.0-windows/DesktopShell.dll"


@contextlib.contextmanager
def backend(data, project):
    process = subprocess.Popen(
        ["dotnet", str(DLL), "--ui-origin-fixture", str(data), str(project)],
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, text=True, encoding="utf-8",
    )
    try:
        yield json.loads(process.stdout.readline())
    finally:
        process.communicate(input="\n", timeout=15)
        assert process.returncode == 0


def open_page(context, server, mobile):
    page = context.new_page()
    origin = server["origin"].rstrip("/")
    page.add_init_script(
        "if (location.origin === " + json.dumps(origin) + ") {"
        "window.__JMDOWNLOAD_TOKEN__=" + json.dumps(server["token"]) + ";"
        + ('window.__JMDOWNLOAD_PLATFORM__="android";' if mobile else
           'window.__JMDOWNLOAD_DESKTOP__=true;') + "}"
    )
    page.goto(origin + "/?demo=1")
    page.wait_for_function("document.querySelector('#batchFavoriteButton') !== null")
    if mobile:
        page.locator("#searchEntry").evaluate("el=>el.click()")
    return page


with sync_playwright() as pw:
    browser = pw.chromium.launch(channel="msedge", headless=True)
    for mobile in (False, True):
        context = browser.new_context(service_workers="block")
        project = ROOT / "mobile" if mobile else ROOT
        with tempfile.TemporaryDirectory() as data:
            with backend(data, project) as first:
                p = open_page(context, first, mobile)
                with p.expect_response(lambda r: r.url.endswith("/api/ui-state") and r.request.method == "PATCH"
                                       and "offline-audit" in (r.request.post_data or "") and r.ok):
                    p.locator("#searchInput").evaluate("el=>{el.value='offline-audit';el.form.requestSubmit()}")
                assert "offline-audit" in json.loads((Path(data) / "ui-state.json").read_text())["jm-recent-v2"]
                p.close()
            with backend(data, project) as second:
                assert first["origin"] != second["origin"], "fixture needs two distinct ports"
                p = open_page(context, second, mobile)
                assert "offline-audit" in p.locator("#recentSearches").inner_text()
                p.close()
        context.close()
        print(("mobile" if mobile else "desktop") + ": search record survived a different backend port")
    browser.close()
