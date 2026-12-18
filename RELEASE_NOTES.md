# Release Notes

## 1.3.0 - 2026-12-18

### Performance
Measured on a dossier-like report (logo in the header, page numbers, four A4 scans at 300 dpi, a 3,000-row table, 374 pages): 3.2 s → 0.18 s, 3.1 GB → 0.42 GB allocated and 1.4 GB → 0.3 GB peak memory. The content of every page is the same as in 1.2.0; only colour JPEGs are now embedded as they are instead of re-encoded (see below).
- The layout pass of auto-pagination measures on an `XGraphics` measure context instead of drawing every page into a throw-away `PdfDocument`, so nothing is drawn or encoded twice.
- Images are read once per generation. Measuring reads only the size from the image header; the pixels are decoded once, when the PDF takes the image in, and released right after. Every use of the same `source` shares one image, so a logo in the header of every page is stored in the PDF once (it was stored once per page).
- A colour JPEG (baseline or progressive, 8-bit, three components) goes into the PDF as it is, instead of being decoded and re-encoded at quality 75: no loss of quality and no decoding time (ten A4 scans: 850 ms → 85 ms). The PDF holds the JPEG at its own quality, so it can be larger or smaller than before; downscale or recompress scans before they go into a report to control the size. Greyscale, CMYK, 12-bit, lossless and arithmetic-coded JPEGs are re-encoded as before.
- Long tables: rows are laid out once per pass (measuring and drawing a row share the layout), the parts of a split table share their rows instead of copying every remaining row on every page, and `keepWithNext` before a table measures only the start of the table. Fonts and brushes are made once per generation instead of once per cell.
- Text widths for wrapping and table cells are computed from glyph widths that are learned once per typeface, with the same arithmetic as PdfSharpCore, so the result is identical to the last bit. `XGraphics.MeasureString` takes a global lock and looks up the font by a string key on every call. Images are looked up by their source reference first, so a data URI of megabytes is no longer hashed on every use, and whether a file is a PDF is checked once. A plain table cell measures its last line only when it has a leader. Dossier 207 → 184 ms, ten scans 81 → 63 ms.
- Word wrapping measures every word once and adds up the widths instead of measuring the whole line after every word; a line that comes within rounding of the edge is still measured as a whole, so the lines are the same.
- `GenerateToFile` writes straight to the file instead of through a byte array. It writes next to the target and moves the file into place when it is complete, so a failed generation leaves no half-written file and keeps an existing one.

### Fixes
- With auto-pagination, `{pageNumber}` and `{pageCount}` in a paragraph in the body showed "1" on every page: the layout pass filled them in as page 1 of 1 and kept that text. A paragraph now shows the page it starts on and the real page count. Because the count is only known at the end, a template that shows `{pageCount}` in a body paragraph is laid out a second time with the count found; other templates are laid out once, as before. A paragraph that moves to the next page as a whole takes the number of that page; the rest of a paragraph split over pages keeps the number of its first page.
- A re-encoded image is always a colour JPEG. ImageSharp kept the colour type of the source, so a greyscale JPEG went into the PDF with one component while the PDF declares it DeviceRGB.
- Data binding escapes text values for JSON: a quote, backslash or newline in the data no longer breaks the template, and data can no longer add elements to it.

### Tests
- Added `RenderingEfficiencyTests` (images stored once, image size without decoding, missing and invalid images, long tables over many pages, auto-pagination in landscape, wrapping against the old algorithm, `GenerateToFile` on failure) and escaping tests in `DataBinderTests`, a test that `TextMeasure` matches `MeasureString` exactly, `JpegPassThroughTests` for which JPEGs pass through unchanged, and `PagePlaceholderTests` for page numbers in body paragraphs (the tests see internals through `InternalsVisibleTo`).

### Upgrade Notes
- Backward compatible in the API; `TableRenderer.MeasureStart` is new.
- A colour JPEG is now embedded as it is instead of re-encoded at quality 75. Pages look the same or better, but a PDF with high-quality scans can be larger than with 1.2.0; downscale or recompress scans before they go into a report to control the size.
- `GenerateToFile` writes a temporary file in the folder of the output and moves it into place, so the process needs write access to that folder (as it already did to create the file).

## 1.2.0 - 2026-11-10

1.1.5 was not published; its `keepWithNext` ships with this release.

### Highlights
- Long words no longer run over the edge of their column or paragraph. A word wider than a line on its own (a file name, an identifier, a URL) is broken inside, after a separator such as `_`, `-` or `/` when there is one. Paragraphs and table cells share one wrapper (`TextWrapper`), and table cells now honour newlines.
- Per-cell styles on table rows: `cellStyles` holds a `backgroundColor`, `textColor`, `isBold` and `fontSize` per cell over the style of the row. With `badge: true` the background is a rounded label around the text instead of a filled cell, to show a status; `dotColor` puts a small dot before the text of the badge.
- More cell styling: `leader: true` fills the rest of the last line with a dotted leader (with `leaderColor`), as a table of contents does before its page number; `borderBottomColor` and `borderBottomWidth` draw a line along the bottom of the cell to separate rows; `indent` moves the content to the right, as a tree indents its children.
- Text runs in a cell: `cellStyles[].runs` replaces the cell text with pieces that each have their own `fontSize`, `isBold`, `isItalic` and `color` (a bold name followed by a muted date, for example). A newline in a run starts a new line and leading spaces are kept. A run with a `backgroundColor` is drawn as a chip that stays on one line, and a run can carry its own `anchor` and `link`.
- Tables take a `verticalAlignment` of `"top"` (default) or `"middle"` for the content of cells in a taller row.
- Anchors and links: every element and table row can carry an `anchor` and a `link`. `PdfGenerator.GenerateWithLayout` returns the PDF with the page and area (in points, from the top-left corner) of every anchor, so a document that is merged with others can link into it or point a table of contents at a heading in the middle of it. A `link` of `"#name"` jumps to the page of that anchor, any other value is opened as a URL.
- New `canvas` element: a drawing area in the flow of the page whose elements are positioned relative to its top-left corner (lines with `x1`/`y1`/`x2`/`y2` too) and do not move the layout cursor. Only the canvas takes up room: its `height`, or without one the bottom of its lowest element. With auto-pagination it moves to the next page as a whole. Meant for diagrams.

### Fixes
- A rectangle with an `x`/`y` was positioned twice from its own coordinates; it now uses the position the page renderer resolved, which is what makes it work inside a canvas.

### Dependencies
- `SixLabors.ImageSharp` is now referenced directly at 2.1.13. PdfSharpCore 1.3.67 pulls in ImageSharp 1.0.4, which has known vulnerabilities.

### Internal
- Elements copy themselves with `PdfElement.Clone()` (a member-wise copy; tables, rows, paragraphs and canvases copy their lists). The four hand-written copies in `PdfGenerator`, `PageRenderer`, `TableRenderer` and `ParagraphRenderer` are gone; they were the cause of the `DataFontSize`, `NoBorders` and `IsBold` bugs fixed in 1.1.3 and 1.1.5, and a new property is now copied without extra code.

### Tests
- Added `LayoutFeatureTests`: breaking long words in tables and paragraphs, cell styles surviving pagination, bold cell styles, anchors on continuation pages, links to anchors and the layout of a canvas, plus text runs, chips, leaders, dots, bottom borders and indents in cells.

### Upgrade Notes
- Backward compatible. Text that used to overflow a narrow column now wraps, so such a row can get taller.

## 1.1.5 - 2026-11-06

### Highlights
- New `keepWithNext` on every element: with auto-pagination, an element (typically a heading) moves to the next page when it does not fit together with the start of the element after it (the first line of a paragraph, or the header and first row of a table). A chain of elements that all keep with next moves as a whole; on a page that holds nothing yet the element is rendered regardless. Templates for earlier versions ignore the property.
- Fixed `IsBold` on table rows being dropped when `TableElement` is cloned during auto-pagination (`PdfGenerator.CloneElement` and `PageRenderer.CloneElement`), so bold rows rendered in the regular face.

### Tests
- Added tests for `keepWithNext`: a heading that fits without its table moves along with it, without the flag only the table moves, and on an empty page the element is rendered anyway.
- Added an integration test that renders a bold table row with auto-pagination enabled and checks the bold face is used.

## 1.1.4 - 2026-04-10

### Highlights
- Rebuild release to ensure the distributed NuGet binaries include the `DataFontSize`/`NoBorders` clone preservation fix used during auto-pagination.

## 1.1.3 - 2026-04-10

### Highlights
- Fixed `DataFontSize` and `NoBorders` not being preserved when `TableElement` is cloned during auto-pagination (`PdfGenerator.CloneElement` and `PageRenderer.CloneElement`).

### Tests
- Added propagation test verifying `DataFontSize` is preserved through auto-pagination cloning.

## 1.1.2 - 2026-04-10

### Highlights
- Fixed table data font-size application so `TableTheme.DataFontSize` is used during table row rendering.
- Scaled table data row height with data font size to prevent oversized rows with small text.

### Tests
- Added PDF generation test with custom table data font size.
- Added propagation test for table data font size from theme to rendered table element.

## 1.1.1 - 2026-04-08

### Highlights
- Merge-fix release after integrating `develop` into `feature/autopager`.
- Preserved auto-pagination improvements and renderer updates during conflict resolution.

### Notes
- No intentional breaking API changes compared to 1.1.0.

## 1.1.0 - 2026-04-08

### Highlights
- Added opt-in automatic pagination for overflowing body content.
- Added continuation page generation when content exceeds page bounds.
- Added paragraph splitting across pages when enabled.
- Added table row continuation across pages when enabled.
- Added continuation controls for repeating header/footer on generated pages.

### Fluent API
- Added `WithAutoPagination(bool enabled = true)`.
- Added `WithAutoPagination(Action<AutoPaginationBuilder>)`.
- Added `SettingsBuilder.AutoPagination(Action<AutoPaginationBuilder>)`.
- Added new `AutoPaginationBuilder` options:
  - `Enabled(bool)`
  - `RepeatHeaderOnContinuation(bool)`
  - `RepeatFooterOnContinuation(bool)`
  - `SplitParagraphs(bool)`
  - `SplitTables(bool)`

### JSON/Model Updates
- Added `settings.autoPagination` support in templates:
  - `enabled`
  - `repeatHeaderOnContinuation`
  - `repeatFooterOnContinuation`
  - `splitParagraphs`
  - `splitTables`

### Reliability
- Added safeguards to prevent infinite continuation loops during pagination.

### Tests
- Added/updated tests for fluent configuration and automatic continuation behavior.
- Full test suite passing at release cut.

### Upgrade Notes
- Behavior is backward compatible by default. Automatic pagination is disabled unless explicitly enabled.
