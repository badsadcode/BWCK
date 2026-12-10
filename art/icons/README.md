# BWCK icon pack

125 designs: 93 core toolbar icons, 19 planned/future toolbar icons, 12 viewport markers, and one app icon.
No changes to the editor or repository.

| Folder | Contents |
|---|---|
| svg/ | 112 toolbar masters, 24 × 24 viewBox |
| png/16/, png/24/, png/32/, png/48/ | Transparent toolbar exports, named id@size.png |
| markers/svg/, markers/png/64/ | Twelve floating viewport badges, 64 × 64 masters and PNGs |
| app/ | app-icon.svg and a transparent 256 × 256 app-icon.png, ready for ICO conversion |
| manifest.json | Every ID with its section, brief status, and exact asset paths |
| BWCK-Icon-Contact-Sheet.png | Every design on dark buttons at 24 and 48 px, with IDs |

Use svg/ when the UI can render SVG; otherwise take the matching PNG size.
The app can handle hover, active, and disabled states itself. Category accent fills use the palette
in ICON_SPEC.md. Status colors for the note pins are kept separate so Todo, Question, Idea, Issue,
and Done can still be told apart by shape. Markers have a 2 px color ring and a translucent dark disc.

First wiring pass: filter manifest.json to status **core** and exclude **Viewport markers**.
Core status on a viewport marker means the entity already existed in the brief, not that it is a toolbar icon.
The export sizes and alpha were checked, and the sheets were reviewed on the editor's three dark backgrounds.
No live BWCK integration test was run.
