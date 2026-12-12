"""Optional offline browser checks for the built site. python -B site/check-layout.py"""
from pathlib import Path
from urllib.parse import urlsplit
from playwright.sync_api import sync_playwright


def main():
    root = Path(__file__).resolve().parent
    output = root / ".build"
    output.mkdir(exist_ok=True)
    mime = {"html": "text/html", "css": "text/css", "js": "text/javascript",
            "svg": "image/svg+xml", "webp": "image/webp"}

    def asset(route):
        url = urlsplit(route.request.url)
        name = url.path[1:] or "index.html"
        if url.netloc != "site.test" or name not in ("index.html", "style.css", "app.js", "keycap.webp", "favicon.svg"):
            return route.abort()
        route.fulfill(path=root / name, content_type=mime[name.split(".")[-1]])

    with sync_playwright() as browser_api:
        browser = browser_api.chromium.launch()
        page = browser.new_page(reduced_motion="reduce", locale="zh-CN")
        page.route("**/*", asset)
        page.add_init_script("""Object.defineProperty(navigator,'clipboard',{ value:{
          writeText: async text => { window.copied = text; }
        }});""")
        errors = []
        page.on("pageerror", lambda error: errors.append(str(error)))
        for width in [320, 390, 768, 1024, 1440]:
            page.set_viewport_size({"width": width, "height": 920})
            page.goto("https://site.test/")
            if width in (390, 1440):
                page.locator("section.hero").screenshot(path=output / f"hero-{width}.png")
            page.locator('[data-copy="prompt"]').first.click()
            assert page.evaluate("window.copied") == "请按照 https://init.aasharp.io 的说明安装 AA#"
            page.locator('[data-scene="4"]').click()
            assert "定时" in page.locator("#phrase").inner_text()
            page.locator("#by-ai").focus()
            for tab in ["shell", "hand", "ai"]:
                page.keyboard.press("ArrowRight")
                assert page.locator(f"#{tab}-method").is_visible()
                assert page.locator(f"#by-{tab}").get_attribute("aria-selected") == "true"
                assert page.evaluate("document.documentElement.scrollWidth") <= width, (width, tab)
                if width in (390, 1440):
                    page.locator("#install").screenshot(path=output / f"install-{tab}-{width}.png")
                if tab == "shell":
                    page.locator('[data-copy="shell-command"]').click()
                    value = page.evaluate("window.copied")
                    assert value == "& ([scriptblock]::Create((Invoke-RestMethod 'https://init.aasharp.io/install.ps1')))"
                    page.locator("#by-shell").focus()
            page.locator("#by-hand").click()
            page.locator('a[href="#architecture"]').click()
            assert page.locator("#architecture").get_attribute("open") is not None
            assert not errors, errors
            print(f"{width}px: navigation, clipboard, install modes and FAQ passed")
        browser.close()


if __name__ == "__main__":
    main()
