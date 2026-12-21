# Design guidelines

These rules describe the existing WPF workspace and apply to every new view, control, and state. Keep changes consistent with `src/OracleTracer.Desktop/MainWindow.xaml`, `Resources/Colors.xaml`, and the feature views.

## Single screen

- Keep the primary workflow in the single `MainWindow`: compact navy toolbar at the top, sessions pane above, trace events and event-details panes below, and a status bar at the bottom.
- Use the existing layout structure: sessions and trace/events panes are resizable regions separated by `GridSplitter`s; the lower workspace splits trace events (left) from event details (right).
- Do not add extra top-level windows for ordinary workflow. Use modal dialogs only for focused input that already follows this pattern (`ConnectDialog`, `TraceOptionsDialog`), and keep transient feedback in the non-modal, non-hit-testable notice banner.
- Inside the details pane, use the existing Details/Raw trace tabs rather than creating parallel windows. Prefer empty-state text in place of unavailable features instead of fake data or disabled placeholder controls that imply functionality.
- Every new feature must fit the existing regions; if a new pane is truly required, keep it within the same window and follow the resizing rules below.

## Plain text status and counts

- Render counts as plain parenthesized text beside headings, for example `Sessions (N)` and `Trace events (N)`, and keep them visible when zero.
- Render connection status, warnings, empty states, event types, and session statuses as readable plain text. Status and type may use semantic foreground color and typography, and selected rows use the existing row-background treatment.
- Do **not** add tags, pills, badges, chips, status dots, colored indicator circles, or glowing indicators. This includes decorative status borders/backgrounds that read as badges. The existing `EnvironmentBadgeText` property is rendered as plain text; its name does not make it a visual badge.
- Do not use icons alone to communicate status. Icons are for actions/navigation and empty-state illustration with adjacent text; keep accessible names/tooltips on icon-only buttons.
- Keep color tokens in `Resources/Colors.xaml` and typography tokens in `Resources/Typography.xaml`; use existing converters for event-kind and session-status text colors rather than introducing new colored markers.
- Messages must stay honest and safe: state when a feature/parser is pending, keep offline limitations visible, and never display credentials, raw connection strings, or unsanitized exception text.

## Keyboard access

- Preserve the existing shortcuts from `MainWindow.xaml.cs`: `Ctrl+O` opens an offline trace file when allowed, and `Ctrl+F` focuses the trace-event search when trace filtering is available, otherwise the session search. Keep shortcuts discoverable in tooltips/help text.
- Keep tab navigation and visible focus. Use `FocusStyles.xaml`/`FocusRingBrush` focus visuals for interactive controls and do not suppress keyboard focus cues.
- Dialogs must support `Enter` for the default action and `Escape` for cancel (`IsDefault`/`IsCancel`), and the connect dialog must focus the first invalid field on validation failure, selecting invalid text where applicable.
- Every interactive control must have a meaningful `AutomationProperties.Name` (and `HelpText` for toolbar/icon actions where useful). Provide keyboard-reachable alternatives to any mouse-only interaction; do not rely on hover for essential information.
- Keep `Ctrl+C`/copy behavior and selectable read-only text for SQL, raw trace, and detail content. New filters/search boxes should remain keyboard reachable and expose clear actions.

## Resizing and layout

- `MainWindow` starts at 1280x760 with `MinWidth="760"` and `MinHeight="460"` and clamps to the current work area on startup. Preserve that behavior and verify the layout at the minimum size and on smaller work areas.
- Keep star-based sizing and minimum sizes on split regions: the vertical session/trace split keeps minimum pane heights, and the events/details split keeps minimum widths (`MinWidth` on columns). Do not replace these with fixed positions that clip or overlap.
- Use `GridSplitter`s for resizable panes with the shared splitter styles and automation names; do not add fixed-width containers that prevent the window from shrinking.
- Prefer wrapping/trimming with tooltips for long values: toolbars use a wrapping `WrapPanel`, headers give remaining width to the content, long file names/statements/identifiers trim with a tooltip for the full value, and dialogs use `SizeToContent="Height"` with a `MinWidth` instead of resizing arbitrarily.
- Use scroll viewers inside dense detail regions; keep columns star-sized or minimum-width-aware, and avoid fixed pixel widths that break at minimum window size or higher DPI.
- Retain `UseLayoutRounding`, `SnapsToDevicePixels`, ClearType text rendering, and Segoe UI/Consolas resources. New controls should inherit the shared styles rather than redefining ad hoc visual states.
