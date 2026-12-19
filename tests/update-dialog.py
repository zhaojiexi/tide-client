"""Offline UI check. Run with Python, Playwright and either Chrome or Edge."""

from pathlib import Path
from urllib.parse import urlsplit

from playwright.sync_api import expect, sync_playwright


ROOT = Path(__file__).resolve().parents[1]
BASE = "https://tide.local/"
STUB = """
window.sent = [];
const webview = new EventTarget();
webview.postMessage = message => sent.push(message);
window.chrome ??= {};
window.chrome.webview = webview;
window.notify = data => webview.dispatchEvent(new MessageEvent('message', {data}));
"""


def serve(route):
    """Keep browser requests local, including statistics and artwork."""
    url = urlsplit(route.request.url)
    if url.netloc != "tide.local":
        return route.abort()
    path = url.path.lstrip("/")
    if path == "current/stats.json":
        path = "data/stats.json"
    local = (ROOT / path).resolve()
    if not local.is_relative_to(ROOT) or not local.is_file() or path.partition("/")[0] not in ("www", "assets", "data"):
        return route.abort()
    route.fulfill(path=local)


def check(browser):
    page = browser.new_page()
    page.route("**/*", serve)
    page.add_init_script(STUB)
    page.set_default_timeout(5000)
    errors = []
    page.on("pageerror", lambda error: errors.append(str(error)))
    dialog = page.locator("#modal.client-dialog[open]")
    badge = page.locator("#client-badge")
    sent = lambda name: page.evaluate("name => sent.filter(x=>x===name).length", name)

    def emit(kind, **fields):
        page.evaluate("msg=>notify(msg)", {"type": kind, **fields})

    def start(auto=True):
        if page.url.startswith(BASE):
            page.evaluate("enabled=>localStorage.setItem('autoClientUpdate',String(enabled))", auto)
        page.goto(BASE + "www/index.html", wait_until="domcontentloaded")
        expect(page.locator("#ranking-rows")).to_be_attached()
        assert sent("settings") == 1
        for _ in range(2):
            emit("status", status="ready", version="0.1.16", source="")
        assert sent("client-check-auto") == int(auto)
        expect(dialog).to_have_count(0)

    def available(visible=True):
        emit("client", status="available", version="0.1.16", latest="0.1.17", visible=visible)
        expect(badge).to_be_visible()
        assert sent("client-install") == 0

    start()
    emit("client", status="checking")
    available()
    expect(dialog).to_be_visible()
    expect(dialog).to_contain_text("v0.1.16")
    expect(dialog).to_contain_text("v0.1.17")
    page.locator("#later-client").click()
    available()
    emit("reopen")
    expect(dialog).to_have_count(0)
    badge.click()
    page.locator("#install-client").click()
    expect(page.locator("#install-client")).to_be_hidden()
    assert sent("client-install") == 1

    for status in ("error", "current", "available"):
        start()
        emit("client", status=status, latest="")
        expect(dialog).to_have_count(0)
        expect(badge).to_be_hidden()

    start()
    available(visible=False)
    expect(dialog).to_have_count(0)
    emit("client-visibility", visible=True)
    expect(dialog).to_be_visible()
    page.keyboard.press("Escape")
    emit("client-visibility", visible=True)
    expect(dialog).to_have_count(0)

    start()
    emit("overlay", inSession=True)
    available()
    expect(dialog).to_have_count(0)
    emit("overlay", inSession=False, reset=True)
    expect(dialog).to_be_visible()

    start()
    page.locator("[data-do=settings]").first.click()
    available()
    expect(page.locator("#modal.configuration[open]")).to_be_visible()
    page.keyboard.press("Escape")
    expect(dialog).to_be_visible()

    start()
    page.locator("[data-do=settings]").first.click()
    page.locator("#auto-client-update").uncheck()
    available()
    page.keyboard.press("Escape")
    emit("reopen")
    expect(dialog).to_have_count(0)

    start(auto=False)
    page.locator("[data-do=settings]").first.click()
    page.locator("#client-check").click()
    assert sent("client-check") == 1
    available()
    page.locator("#client-review").click()
    expect(dialog).to_be_visible()
    assert sent("client-install") == 0
    assert not errors, errors
    page.close()


if __name__ == "__main__":
    with sync_playwright() as driver:
        try:
            browser = driver.chromium.launch(channel="msedge", headless=True)
        except Exception:
            browser = driver.chromium.launch(channel="chrome", headless=True)
        try:
            check(browser)
            print("PASS startup update dialog, deferral, opt-out, manual check and explicit install")
        finally:
            browser.close()
