#!/usr/bin/env -S uv run --script
# /// script
# requires-python = ">=3.11"
# dependencies = ["openrouter>=1.3"]
# ///
"""Translate this mod's Keyed strings from English into the other RimWorld languages.

Only strings that are missing or empty are sent to the model, so a run after adding one key costs
one request per language; a comment right before a key in the English file is sent with it as context (what the
string is for, what its placeholders stand for), which a short or ambiguous string needs; ``--all`` redoes everything and ``--key`` limits a run to given keys. Translations come from
OpenRouter (``OPENROUTER_API_KEY``) through its Python SDK.

Run from the mod root (the directory holding ``Languages/``)::

    uv run Tools/translate.py                 # translate what is missing
    uv run Tools/translate.py --no-translate  # report what is missing, drop stale keys, write nothing new
    uv run Tools/translate.py --all           # redo every string
    uv run Tools/translate.py --all --key RWAI_ModelLarge   # redo one string everywhere
    uv run Tools/translate.py --language German --language Japanese
"""

from __future__ import annotations

import argparse
import asyncio
import contextlib
import json
import os
import sys
import time
import xml.etree.ElementTree as ET
from collections import deque
from pathlib import Path

from openrouter import OpenRouter

LANGUAGES_DIR = Path("Languages")
SOURCE_LANGUAGE = "English"
DEFAULT_MODEL = "google/gemini-3.6-flash"
REQUESTS_PER_MINUTE = 50
CONCURRENCY = 8
# A filled object back from the model, so no quotes, alternatives or notes can leak into the string.
RESPONSE_SCHEMA = {
    "type": "json_schema",
    "json_schema": {
        "name": "translation",
        "strict": True,
        "schema": {
            "type": "object",
            "properties": {"translation": {"type": "string"}},
            "required": ["translation"],
            "additionalProperties": False,
        },
    },
}
# Gemini Flash reasons by default and the reasoning shares the completion budget with the answer;
# OpenRouter refuses to disable it outright but "minimal" keeps it to a few tokens.
REASONING = {"effort": "minimal"}
XML_DECLARATION = '<?xml version="1.0" encoding="utf-8"?>\n'

# RimWorld language folder -> the name the model is asked for
LANGUAGE_NAMES: dict[str, str] = {
    "Arabic": "Arabic",
    "ChineseSimplified": "Simplified Chinese",
    "ChineseTraditional": "Traditional Chinese",
    "Czech": "Czech",
    "Danish": "Danish",
    "Dutch": "Dutch",
    "Estonian": "Estonian",
    "Finnish": "Finnish",
    "French": "French",
    "German": "German",
    "Hungarian": "Hungarian",
    "Italian": "Italian",
    "Japanese": "Japanese",
    "Korean": "Korean",
    "Norwegian": "Norwegian",
    "Polish": "Polish",
    "Portuguese": "European Portuguese",
    "PortugueseBrazilian": "Brazilian Portuguese",
    "Romanian": "Romanian",
    "Russian": "Russian",
    "Slovak": "Slovak",
    "Spanish": "Spanish (Spain)",
    "SpanishLatin": "Latin American Spanish",
    "Swedish": "Swedish",
    "Turkish": "Turkish",
    "Ukrainian": "Ukrainian",
}


class RateLimiter:
    """At most ``per_minute`` acquisitions in any sliding 60 s window."""

    def __init__(self, per_minute: int):
        self._per_minute = per_minute
        self._stamps: deque[float] = deque()
        self._lock = asyncio.Lock()

    async def acquire(self) -> None:
        async with self._lock:
            while True:
                now = time.monotonic()
                while self._stamps and now - self._stamps[0] >= 60:
                    self._stamps.popleft()
                if len(self._stamps) < self._per_minute:
                    self._stamps.append(now)
                    return
                await asyncio.sleep(60 - (now - self._stamps[0]))


class Translator:
    def __init__(self, model: str):
        key = os.environ.get("OPENROUTER_API_KEY")
        if not key:
            sys.exit("OPENROUTER_API_KEY is not set")
        self._client = OpenRouter(api_key=key)
        self._model = model
        self._limiter = RateLimiter(REQUESTS_PER_MINUTE)
        self._slots = asyncio.Semaphore(CONCURRENCY)

    async def __aenter__(self) -> "Translator":
        await self._client.__aenter__()
        return self

    async def __aexit__(self, *exc: object) -> None:
        await self._client.__aexit__(*exc)

    async def translate(self, text: str, language: str, context: str | None = None) -> str:
        async with self._slots:
            await self._limiter.acquire()
            response = await self._client.chat.send_async(
                model=self._model,
                max_tokens=max_tokens_for(text),
                messages=[
                    {
                        "role": "system",
                        "content": (
                            "You translate user-interface strings for a video game mod. "
                            f"Translate the input text into {language}. "
                            "Keep line breaks, placeholders such as {0} and markup exactly as they are. "
                            "Give one translation, no alternatives, no notes."
                            + (f" Context for this string: {context}" if context else "")
                        ),
                    },
                    {"role": "user", "content": text},
                ],
                response_format=RESPONSE_SCHEMA,
                reasoning=REASONING,
            )
        content = response.choices[0].message.content
        return parse_translation(content if isinstance(content, str) else "")


def parse_translation(content: str) -> str:
    body = content.strip()
    if body.startswith("```"):
        body = body.strip("`").removeprefix("json").strip()
    try:
        translation = json.loads(body)["translation"]
    except (ValueError, KeyError, TypeError) as error:
        raise ValueError(f"unexpected reply {content[:80]!r}") from error
    if not isinstance(translation, str) or not translation.strip():
        raise ValueError("empty translation")
    return translation.strip()


def max_tokens_for(text: str) -> int:
    estimated_input = len(text) // 4 + 1
    return min(max(int(estimated_input * 1.5) + 256, 1024), 8192)


def read_keyed(path: Path) -> dict[str, str]:
    """Key -> text for one Keyed XML file, in document order."""
    if not path.exists():
        return {}
    root = ET.parse(path).getroot()
    return {element.tag: element.text or "" for element in root if isinstance(element.tag, str)}


def read_contexts(path: Path) -> dict[str, str]:
    """Key -> the comment right before it in a Keyed XML file, for the keys that have one."""
    if not path.exists():
        return {}
    parser = ET.XMLParser(target=ET.TreeBuilder(insert_comments=True))
    root = ET.parse(path, parser).getroot()
    contexts: dict[str, str] = {}
    comment: str | None = None
    for node in root:
        if node.tag is ET.Comment:
            comment = (node.text or "").strip() or None
            continue
        if comment:
            contexts[str(node.tag)] = comment
        comment = None
    return contexts


def write_keyed(path: Path, strings: dict[str, str]) -> None:
    root = ET.Element("LanguageData")
    for key, text in strings.items():
        ET.SubElement(root, key).text = text
    ET.indent(root, space="    ")
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(XML_DECLARATION + ET.tostring(root, encoding="unicode") + "\n", encoding="utf-8")


async def process_language(
    language: str,
    sources: dict[Path, dict[str, str]],
    translator: Translator | None,
    redo_all: bool,
    keys: set[str] | None,
) -> tuple[int, int, list[str]]:
    """Returns (translated, pending, failures) for one language."""
    translated = pending = 0
    failures: list[str] = []
    for source_path, english in sources.items():
        contexts = read_contexts(source_path)
        target_path = LANGUAGES_DIR / language / source_path.relative_to(LANGUAGES_DIR / SOURCE_LANGUAGE)
        existing = read_keyed(target_path)
        result: dict[str, str] = {}
        jobs: dict[str, asyncio.Task[str]] = {}
        for key, text in english.items():
            current = existing.get(key)
            selected = keys is None or key in keys
            stale = selected and (redo_all or current is None or not current.strip())
            if not stale:
                result[key] = current if current is not None else text
                continue
            if translator is None:
                pending += 1  # a dry run leaves the key out rather than planting English text
                continue
            result[key] = text
            jobs[key] = asyncio.create_task(translator.translate(text, LANGUAGE_NAMES[language], contexts.get(key)))
        for key, job in jobs.items():
            try:
                result[key] = await job
                translated += 1
            except Exception as error:  # noqa: BLE001 - report every failure, keep going
                failures.append(f"{language}/{source_path.name}:{key}: {error}")
        write_keyed(target_path, result)
    return translated, pending, failures


async def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--no-translate", action="store_true", help="sync keys and files without calling the model")
    parser.add_argument("--all", action="store_true", help="retranslate every string, not only the missing ones")
    parser.add_argument("--language", action="append", choices=sorted(LANGUAGE_NAMES), help="limit to these languages")
    parser.add_argument("--key", action="append", help="limit to these keys (repeatable)")
    parser.add_argument("--model", default=DEFAULT_MODEL, help=f"OpenRouter model id (default {DEFAULT_MODEL})")
    args = parser.parse_args()

    source_dir = LANGUAGES_DIR / SOURCE_LANGUAGE / "Keyed"
    if not source_dir.is_dir():
        sys.exit(f"{source_dir} not found; run from the mod root")
    sources = {path: read_keyed(path) for path in sorted(source_dir.rglob("*.xml"))}
    languages = args.language or sorted(LANGUAGE_NAMES)
    keys = set(args.key) if args.key else None

    async with contextlib.AsyncExitStack() as stack:
        translator = None if args.no_translate else await stack.enter_async_context(Translator(args.model))
        results = await asyncio.gather(*(process_language(lang, sources, translator, args.all, keys) for lang in languages))
    failures: list[str] = []
    for language, (translated, pending, failed) in zip(languages, results, strict=True):
        state = f"{translated} translated" if translator else f"{pending} pending"
        if failed:
            state += f", {len(failed)} failed"
        print(f"{language:20} {state}")
        failures.extend(failed)
    for failure in failures:
        print(failure, file=sys.stderr)
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(asyncio.run(main()))
