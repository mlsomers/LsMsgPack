# Docs

- Describe the current behavior only, without the history of earlier versions.
- The `README.md` next to each packable project is its nuget.org page (absolute links, no mermaid): keep their examples in sync with these docs when the public API changes.
- `Comparison.md`: the numbers of its tables are colored by `color-tables.py` (math markup, GitHub strips `style`): edit the numbers, then run `python3 docs/color-tables.py docs/Comparison.md` (it removes its own colors first). The rows are the medians of three runs of the interop benchmarks (see the page).
- `Compatibility.md` documents the settings per library from `LsMsgPackInteropTests`: keep both in sync.
- `configurator.html` and `cloud-savings.html` are hosted at `http://infotopie.nl/LsMsgPack/` (uploaded by the maintainer, linked from the READMEs, `Comparison.md`, `Compression.md`, `TypeScriptClient.md` and the wizard): their numbers are copies of `Comparison.md`, `Compression.md`, `References.md`, `ExtensionData.md` and `SourceGenerator.md` (the configurator's `PROFILES` and `estimate`), and the configurator's options, presets and code follow `MsgPackOptions`/`LsMsgPackOptions`/`LsMsgPackPresets`: update them when those change, and say they need uploading again.
- `Wizard/` is a decision tree for beginners (questions `Files*.md`/`Network*.md`, setups `Setup-*.md`, `Extras.md`): its setups repeat packages, settings and code of the other docs, so update them too when those change.
