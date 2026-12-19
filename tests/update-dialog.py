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
    page.add_init_script("""
        const choice = sessionStorage.getItem('testNextAutoUpdate');
        if (choice !== null) {
            sessionStorage.removeItem('testNextAutoUpdate');
            localStorage.setItem('autoClientUpdate', choice);
            localStorage.removeItem('lastClientAttempt');
        }
    """)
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
            # Reset on the new document so the old page cannot consume its check.
            page.evaluate("enabled=>sessionStorage.setItem('testNextAutoUpdate',String(enabled))", auto)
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
    tip = page.locator("#display-mode-tip")
    expect(tip).to_be_visible()
    expect(tip).to_contain_text("Esc → 视频 → 窗口模式 → 无边框")
    project = page.get_by_role("link", name="打开潮汐海斗 GitHub 项目")
    expect(project).to_have_attribute("href", "https://github.com/zhaojiexi/tide-client")
    project.click()
    assert sent("project-home") == 1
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


def check_schedule(browser):
    """Drive real app messages and a virtual clock without contacting an update server."""
    page = browser.new_page()
    page.set_default_timeout(5000)
    page.route("**/*", serve)
    page.add_init_script(STUB)
    page.clock.install(time="2026-12-19T00:00:00Z")
    page.clock.pause_at("2026-12-19T00:01:00Z")
    errors = []
    page.on("pageerror", lambda error: errors.append(str(error)))
    source = "https://github.com/zhaojiexi/tide-data"
    hour = 3_600_000

    def emit(kind, **fields):
        page.evaluate("msg=>notify(msg)", {"type": kind, **fields})

    def start(feed=source):
        page.goto(BASE + "www/index.html", wait_until="domcontentloaded")
        expect(page.locator("#ranking-rows")).to_be_attached()
        emit("status", status="ready", version="0.1.17", source=feed)

    def counts(data, auto, manual=0):
        actual = page.evaluate("""['update','client-check-auto','client-check']
            .map(name=>sent.filter(x=>x===name).length)""")
        assert actual == [data, auto, manual], actual

    def click(selector):
        page.locator(selector).first.evaluate("el=>el.click()")

    start()
    counts(1, 1)
    emit("status", status="current")
    emit("client", status="current")
    page.clock.fast_forward(6 * hour - 1)
    emit("reopen")
    counts(1, 1)
    start()  # Same profile, one millisecond before the deadline.
    counts(0, 0)
    assert page.evaluate("sent.includes('client-restore')")
    page.clock.fast_forward(1)
    counts(1, 1)
    emit("status", status="error")
    emit("client", status="error")
    emit("reopen")
    emit("clock-changed")
    counts(1, 1)
    start()
    counts(0, 0)
    emit("client", status="available", latest="0.1.18", visible=True)
    expect(page.locator("#modal.client-dialog[open]")).to_be_visible()
    click("#later-client")
    page.clock.fast_forward(hour)
    for i in (1, 2):
        click(".data-bar .data-check")
        counts(i, 0)
        emit("status", status="current")
    page.clock.fast_forward(5 * hour)
    counts(2, 1)  # A manual statistics check did not delay the client check.
    emit("client", status="current")
    click("[data-do=settings]")
    for i in (1, 2):
        click("#client-check")
        counts(2, 1, i)
        emit("client", status="current")
    page.clock.fast_forward(hour)
    counts(3, 1, 2)
    emit("status", status="current")
    click("#auto-update")
    click("#auto-client-update")
    page.clock.fast_forward(12 * hour)
    emit("reopen")
    counts(3, 1, 2)
    click("#check")
    click("#client-check")
    counts(4, 1, 3)
    emit("status", status="current")
    emit("client", status="current")
    click("#auto-update")
    click("#auto-client-update")
    counts(4, 1, 3)
    start("https://github.com/example/new-source")
    counts(1, 0)
    start("")
    counts(0, 0)
    page.clock.fast_forward(13 * hour)
    emit("clock-changed")
    counts(0, 1)  # No burst of missed checks and no offline data request.
    emit("client", status="current")
    page.evaluate("localStorage.setItem('lastClientAttempt', String(Date.now()+60000))")
    start()
    counts(1, 1)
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
            check_schedule(browser)
            print("PASS six-hour schedule, restart, failures, separate manual checks and offline mode")
        finally:
            browser.close()
