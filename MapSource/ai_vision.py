"""Optional AI image reading for Create Area, through any OpenAI-compatible endpoint.

The player supplies their own key. Nothing here is required: without a key, past the
request limit, with a bad setting, or when a request fails, callers get None and keep
the existing rules. Answers are untrusted: callers check every field and clamp values.

Use it from the main build process only (not parallel_pool workers): the request limit
and the receipt written into the map package count this process's requests.

Settings (environment, passed through from the player's Windows user settings):
  BOROUGH_AI_API_KEY        API key for the endpoint below.
  DEEPSEEK_API_KEY          Accepted too, but only for DeepSeek's own endpoint.
  BOROUGH_AI_BASE_URL       Default https://api.deepseek.com. Any OpenAI-compatible
                            endpoint works, e.g. https://api.openai.com/v1, or a local
                            server such as http://localhost:11434/v1 (no key needed).
  BOROUGH_AI_MODEL          Default deepseek-flash.
  BOROUGH_AI_MAX_REQUESTS   Paid requests allowed per build (default 4000).
  BOROUGH_AI_CONCURRENCY    Requests in flight at once (default 12, at most 64).
  BOROUGH_AI=0              Turns AI reading off even when a key is set.

Answers are cached by endpoint, model, task, prompt, options and image, so rebuilding
an area asks nothing again. The key is only ever sent in the Authorization header.
"""
import atexit
import base64
import hashlib
import io
import json
import os
import threading
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.error import HTTPError
from urllib.parse import urlparse
from urllib.request import HTTPRedirectHandler, ProxyHandler, Request, build_opener

from area_progress import activity

DEFAULT_BASE_URL = "https://api.deepseek.com"
DEFAULT_MODEL = "deepseek-flash"
DEFAULT_MAX_REQUESTS = 4000
DEFAULT_CONCURRENCY = 12
MAX_CONCURRENCY = 64
IMAGE_SIDE = 1300          # DeepSeek resizes to about this; sending more only costs upload time.
JPEG_QUALITY = 88
REQUEST_SECONDS = 90
RESPONSE_BYTES = 2 * 1024 * 1024
ANSWER_CHARS = 64 * 1024
ATTEMPTS = 3
RETRY_STATUS = {408, 409, 429, 500, 502, 503, 504}
ACCOUNT_STATUS = {401, 402, 403}   # Wrong key, no balance, or refused: no later request can succeed.
FAILURES_IN_A_ROW = 25
LOCAL_HOSTS = {"localhost", "127.0.0.1", "::1"}
DEEPSEEK_HOST = "api.deepseek.com"


class _NoRedirect(HTTPRedirectHandler):
    """Never forward the Authorization header to another address."""
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        raise HTTPError(req.full_url, code, "AI endpoint redirected", headers, fp)


class _Blank(ValueError):
    """JSON mode sometimes answers with only whitespace; DeepSeek advises asking again."""


def _setting(env, name, default, most=None):
    value = env.get(name, "").strip()
    if not value:
        return default
    if not (value.isascii() and value.isdigit()) or int(value) < 1:
        raise ValueError(f"{name} must be a positive whole number.")
    return min(int(value), most) if most else int(value)


def _endpoint(base):
    url = urlparse(base)
    if url.username or url.password or "?" in base or "#" in base:
        raise ValueError("BOROUGH_AI_BASE_URL must be a plain address.")
    if url.scheme == "https" and url.hostname:
        return base.rstrip("/") + "/chat/completions", False
    if url.scheme == "http" and url.hostname in LOCAL_HOSTS:
        return base.rstrip("/") + "/chat/completions", True
    raise ValueError("BOROUGH_AI_BASE_URL must use https (or http on this computer).")


def encode_image(image):
    """JPEG or PNG bytes pass through; an RGB array or PIL image becomes a JPEG."""
    if isinstance(image, (bytes, bytearray)):
        data = bytes(image)
        if data[:3] == b"\xff\xd8\xff" or data[:8] == b"\x89PNG\r\n\x1a\n":
            return data
        raise ValueError("AI images must be JPEG or PNG.")
    from PIL import Image
    picture = Image.fromarray(image) if not isinstance(image, Image.Image) else image
    if picture.mode != "RGB":
        picture = picture.convert("RGB")
    if max(picture.size) > IMAGE_SIDE:
        picture = picture.copy()
        picture.thumbnail((IMAGE_SIDE, IMAGE_SIDE), Image.Resampling.LANCZOS)
    out = io.BytesIO()
    picture.save(out, "JPEG", quality=JPEG_QUALITY)
    return out.getvalue()


def _no_constant(name):
    raise ValueError(f"AI answer used {name}")


def _answer(text):
    """The model's JSON object, tolerating a fenced code block around it."""
    text = text.strip()
    if len(text) > ANSWER_CHARS:
        raise ValueError("AI answer too long")
    if text.startswith("```"):
        text = text.split("\n", 1)[1] if "\n" in text else ""
        text = text.rsplit("```", 1)[0]
    value = json.loads(text, parse_constant=_no_constant)
    if not isinstance(value, dict):
        raise ValueError("AI answer was not a JSON object")
    return value


def _count(usage, name):
    value = usage.get(name) if isinstance(usage, dict) else None
    return value if isinstance(value, int) and 0 <= value < 10 ** 9 else 0


class VisionAI:
    """One build's connection: settings, cache, request limit and usage receipt."""

    def __init__(self, environ=None):
        env = os.environ if environ is None else environ
        self.base = (env.get("BOROUGH_AI_BASE_URL") or DEFAULT_BASE_URL).strip()
        self.model = (env.get("BOROUGH_AI_MODEL") or DEFAULT_MODEL).strip()
        self.lock = threading.Lock()
        self.counts = dict(requests=0, cached=0, answered=0, failed=0, skippedOverLimit=0)
        self.tokens = dict(prompt=0, completion=0, cacheHit=0)
        self.failures = {}
        self.in_a_row = 0
        self.problem = None
        self.pool = None
        self.cache = None
        self.key = ""
        self.local = False
        self.enabled = False
        self.max_requests = DEFAULT_MAX_REQUESTS
        self.concurrency = DEFAULT_CONCURRENCY
        try:
            self.url, self.local = _endpoint(self.base)
            self.max_requests = _setting(env, "BOROUGH_AI_MAX_REQUESTS", DEFAULT_MAX_REQUESTS)
            self.concurrency = _setting(env, "BOROUGH_AI_CONCURRENCY", DEFAULT_CONCURRENCY, MAX_CONCURRENCY)
        except ValueError as error:
            self.problem = str(error)  # A typo in a setting turns AI off; it never stops a build.
            return
        self.key = (env.get("BOROUGH_AI_API_KEY") or "").strip()
        if not self.key and urlparse(self.base).hostname == DEEPSEEK_HOST:
            self.key = (env.get("DEEPSEEK_API_KEY") or "").strip()
        self.enabled = env.get("BOROUGH_AI", "").strip() != "0" and bool(self.key or self.local)
        from area_downloads import cache_folder
        folder = cache_folder()
        self.cache = folder / "AI" if folder else None
        self.opener = build_opener(_NoRedirect(), *([ProxyHandler({})] if self.local else []))

    def describe(self):
        if self.problem:
            return "AI image reading is off: " + self.problem
        if not self.enabled:
            return "AI image reading is off" + ("" if self.key or self.local else " (no API key set)")
        host = urlparse(self.base).hostname
        return f"AI image reading on · {self.model} at {host} · up to {self.max_requests} requests"

    # ----- cache -----

    def _cache_key(self, task, version, prompt, options, image_bytes):
        digest = hashlib.sha256()
        for part in (self.base, self.model, task, str(version), prompt, options):
            digest.update(part.encode("utf-8") + b"\0")
        digest.update(hashlib.sha256(image_bytes).digest())
        return digest.hexdigest()

    def _cached(self, key):
        if self.cache is None:
            return None
        try:
            saved = json.loads((self.cache / key[:2] / (key + ".json")).read_text("utf-8"))
            answer = saved.get("answer") if isinstance(saved, dict) else None
        except (OSError, ValueError, RecursionError):
            return None
        return answer if isinstance(answer, dict) else None

    def _save(self, key, task, answer):
        if self.cache is None:
            return
        path = self.cache / key[:2] / (key + ".json")
        tmp = path.with_suffix(f".{os.getpid()}.{threading.get_ident()}.tmp")
        try:
            path.parent.mkdir(parents=True, exist_ok=True)
            tmp.write_text(json.dumps(dict(task=task, model=self.model, answer=answer)), "utf-8")
            os.replace(tmp, path)
        except OSError:
            tmp.unlink(missing_ok=True)  # A full or read-only cache must not stop a build.

    # ----- requests -----

    def _claim(self):
        """Take one paid request from the limit; every network attempt counts."""
        with self.lock:
            if not self.enabled:
                return False
            if self.counts["requests"] >= self.max_requests:
                self.counts["skippedOverLimit"] += 1
                return False
            self.counts["requests"] += 1
            return True

    def _failed(self, reason, stop=False):
        with self.lock:
            self.counts["failed"] += 1
            self.failures[reason] = self.failures.get(reason, 0) + 1
            self.in_a_row += 1
            if self.enabled and (stop or self.in_a_row >= FAILURES_IN_A_ROW):
                self.enabled = False
                self.problem = (f"stopped after {reason}" if stop
                                else f"stopped after {self.in_a_row} failed requests in a row")
                activity("AI image reading " + self.problem + "; the build continues without it")

    def _post(self, body):
        headers = {"Content-Type": "application/json", "Accept": "application/json",
                   "User-Agent": "BoroughDrive (district builder)"}
        if self.key:
            headers["Authorization"] = "Bearer " + self.key
        request = Request(self.url, data=body, headers=headers, method="POST")
        with self.opener.open(request, timeout=REQUEST_SECONDS) as reply:
            raw = reply.read(RESPONSE_BYTES + 1)
        if len(raw) > RESPONSE_BYTES:
            raise ValueError("AI response too large")
        return json.loads(raw)

    def ask(self, task, version, prompt, image, *, max_tokens=1200, detail="high"):
        """Ask about one image; return the model's JSON object, or None.

        task and version name the question for the cache: bump version when the
        prompt or the expected answer changes. JSON mode needs the word json in
        the prompt, with an example of the answer."""
        if "json" not in prompt.lower():
            raise ValueError("AI prompts must mention json and show the expected answer.")
        if not self.enabled:
            return None
        data = encode_image(image)
        key = self._cache_key(task, version, prompt, f"{max_tokens}/{detail}", data)
        saved = self._cached(key)
        if saved is not None:
            with self.lock:
                self.counts["cached"] += 1
            return saved
        mime = "image/png" if data[:4] == b"\x89PNG" else "image/jpeg"
        request = {
            "model": self.model,
            "messages": [{"role": "user", "content": [
                {"type": "text", "text": prompt},
                {"type": "image_url", "image_url": {
                    "url": f"data:{mime};base64," + base64.b64encode(data).decode("ascii"),
                    "detail": detail}}]}],
            "response_format": {"type": "json_object"},
            "max_tokens": max_tokens,
            "temperature": 0,
        }
        if urlparse(self.base).hostname == DEEPSEEK_HOST:
            request["thinking"] = {"type": "disabled"}  # On by default; it spends output tokens.
        body = json.dumps(request).encode("utf-8")
        for attempt in range(ATTEMPTS):
            last = attempt + 1 == ATTEMPTS
            if not self._claim():
                return None
            try:
                reply = self._post(body)
                usage = reply.get("usage") if isinstance(reply, dict) else None
                with self.lock:
                    self.tokens["prompt"] += _count(usage, "prompt_tokens")
                    self.tokens["completion"] += _count(usage, "completion_tokens")
                    self.tokens["cacheHit"] += _count(usage, "prompt_cache_hit_tokens")
                content = reply["choices"][0]["message"]["content"]
                if content is None or (isinstance(content, str) and not content.strip()):
                    raise _Blank()
                if not isinstance(content, str):
                    raise ValueError("AI answer was not text")
                answer = _answer(content)
            except HTTPError as error:
                error.close()
                if error.code in ACCOUNT_STATUS:
                    self._failed(f"HTTP {error.code}", stop=True)
                    return None
                if error.code in RETRY_STATUS and not last:
                    wait = error.headers.get("Retry-After") if error.headers else None
                    time.sleep(min(30., float(wait)) if wait and wait.isascii() and wait.isdigit() else 2. ** attempt)
                    continue
                self._failed(f"HTTP {error.code}")
                return None
            except _Blank:
                if not last:
                    continue
                self._failed("blank answer")
                return None
            except (ValueError, KeyError, IndexError, TypeError, AttributeError, RecursionError):
                self._failed("unreadable answer")
                return None
            except Exception as error:  # Network trouble of any kind: try again, then give up quietly.
                if not last:
                    time.sleep(2. ** attempt)
                    continue
                self._failed(type(error).__name__)
                return None
            with self.lock:
                self.counts["answered"] += 1
                self.in_a_row = 0
            self._save(key, task, answer)
            return answer
        return None

    def submit(self, task, version, prompt, image, **options):
        """Start ask() in the background and return its Future, or None when AI is off."""
        if not self.enabled:
            return None
        with self.lock:
            if self.pool is None:
                self.pool = ThreadPoolExecutor(self.concurrency, thread_name_prefix="ai-vision")
                # A failed or cancelled build must not wait for, or pay for, queued requests.
                atexit.register(self.pool.shutdown, wait=False, cancel_futures=True)
        return self.pool.submit(self.ask, task, version, prompt, image, **options)

    def ask_many(self, task, version, prompt, images, **options):
        """Ask the same question about many images at once, answers in input order."""
        images = list(images)
        if not self.enabled or not images:
            return [None] * len(images)
        with ThreadPoolExecutor(min(self.concurrency, len(images)), thread_name_prefix="ai-vision") as pool:
            return list(pool.map(lambda image: self.ask(task, version, prompt, image, **options), images))

    # ----- report -----

    def receipt(self):
        with self.lock:
            return dict(endpoint="this computer" if self.local else urlparse(self.base).hostname,
                        model=self.model, requestLimit=self.max_requests, stopped=self.problem,
                        **self.counts, tokens=dict(self.tokens), failures=dict(self.failures))

    def report(self, folder=None):
        """Log a one-line summary and, given a folder, write ai-vision.json there."""
        receipt = self.receipt()
        if receipt["requests"] or receipt["cached"]:
            line = (f"AI image reading · {receipt['answered']} answered, {receipt['cached']} from cache, "
                    f"{receipt['failed']} failed · {receipt['tokens']['prompt']} input and "
                    f"{receipt['tokens']['completion']} output tokens")
            if receipt["skippedOverLimit"]:
                line += f" · {receipt['skippedOverLimit']} skipped at the request limit"
            activity(line)
        if folder is not None:
            Path(folder, "ai-vision.json").write_text(json.dumps(receipt, indent=2), "utf-8")
        return receipt


_shared = None
_shared_lock = threading.Lock()


def shared():
    """The build's connection, created on first use."""
    global _shared
    with _shared_lock:
        if _shared is None:
            _shared = VisionAI()
            if _shared.enabled or _shared.problem:
                activity(_shared.describe())
        return _shared


def used():
    """The connection if this build made or reused AI requests, else None."""
    ai = _shared
    return ai if ai is not None and (ai.counts["requests"] or ai.counts["cached"]) else None
