# Image assets and attribution

The application identity uses the user-supplied blue geometric logo. Its original
ownership and licensing terms apply.

| Asset under `AppIcons/` | Purpose |
| --- | --- |
| `logo-source.png` | Original artwork for editing. The build excludes this file from the app. |
| `win-optimizer.png` | Interface tile; rounded neutral perimeter, original colored pixels |
| `win-optimizer.ico` | Executable, window and installer icon; 16, 20, 24, 32, 40, 48, 64, 128 and 256 pixel frames |

Shortcuts, file associations and the uninstall entry use the executable's embedded
icon. [Build the app](../../../docs/DEVELOPMENT.md#build-locally) to copy current assets and
embed the ICO.

## Interface artwork

Each banner illustration uses one PNG. The app applies the selected accent hue
at runtime and preserves transparency.

The Disks tool banner uses `Scan/disks.png`. ImageGen generated the original
illustration for win-optimizer.

```text
Use case: stylized-concept. A single transparent hero illustration for a Windows disk utilities page. A compact graphite external SSD and a small brushed-metal storage drive, composed as one coherent premium product-render scene at a three-quarter angle. A restrained luminous violet orbital arc ties them together. Cool lavender highlights, graphite metal, subtle contact shadows. Wide silhouette with generous transparent padding on all sides. Clean readable forms at 240 pixels wide. Genuine alpha background. No text, logo, watermark, UI, monitor, or laptop.
```

Navigation and the Custom icon pack use original 24-unit drawings authored for
win-optimizer. Navigation paths are authored in
`Features/Common/Resources/FeatureIcons.xaml`; the Custom drawing definitions and
semantic aliases are authored in `extras/generate-icons.py`. The generator preserves
navigation/symbol paths and writes Custom paths into the same resource dictionary,
with name lookup in `CustomIconCatalog.cs`.

Run from the repository root with Python's standard library:

```powershell
python extras/generate-icons.py
python extras/generate-icons.py --check
```

The first command updates the generated resources; `--check` verifies them without
writing. Navigation strokes and Custom filled outlines inherit the host's foreground
color, including theme and high-contrast changes. Explicit Fluent symbols use the
declared icon library. The project's license applies to the original drawings.

Licenses and attributions for Fluent symbols and installed-program logos are in
[THIRD-PARTY-NOTICES.txt](../../../THIRD-PARTY-NOTICES.txt).
