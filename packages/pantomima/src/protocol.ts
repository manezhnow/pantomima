// Mirrors crates/pantomima-protocol. Keep the two in step; see docs/protocol.md.

export const PROTOCOL_VERSION = 1;

export type Role =
  | 'application' | 'window' | 'dialog' | 'button' | 'checkbox' | 'radio' | 'textbox' | 'combobox'
  | 'list' | 'listitem' | 'menu' | 'menubar' | 'menuitem' | 'tab' | 'tablist' | 'tree' | 'treeitem'
  | 'table' | 'row' | 'cell' | 'slider' | 'progressbar' | 'scrollbar' | 'statusbar' | 'toolbar'
  | 'text' | 'image' | 'link' | 'group' | 'pane' | 'unknown';

export interface Rect {
  x: number;
  y: number;
  width: number;
  height: number;
}

export interface States {
  visible: boolean;
  enabled: boolean;
  focused: boolean;
  checked?: boolean;
  expanded?: boolean;
  selected: boolean;
}

export interface ElementInfo {
  role: Role;
  name: string;
  value?: string;
  testId?: string;
  nativeRole?: string;
  /** Id of the process that owns the element, when the platform reports one. */
  pid?: number;
  states: States;
  bounds?: Rect;
}

export type MouseButton = 'left' | 'right' | 'middle';

export type ActionRoute = 'semantic' | 'background_input' | 'foreground_input';
export type Effect = 'confirmed' | 'unverifiable' | 'suspected_noop';

export interface ActionResult {
  route: ActionRoute;
  effect: Effect;
}

export interface Snapshot {
  snapshotId: string;
  text: string;
}

/** A PNG of an element or a window, from `element.screenshot` or `window.screenshot`. */
export interface Screenshot {
  /** `image/png` for now. */
  mimeType: string;
  /** The image, base64-encoded. */
  data: string;
  /** Size of the image in pixels. */
  width: number;
  height: number;
  /** Image pixels per unit of `bounds`: 2 on a Retina display, where bounds are in points. */
  scale: number;
  /** The area captured, in the same screen coordinates as `ElementInfo.bounds`. */
  bounds: Rect;
}

export interface InspectedElement {
  /** Valid while this inspection is the latest snapshot. */
  ref: string;
  /** 0 for the window (or scope), 1 for its children, and so on. */
  depth: number;
  /** Matches this element and nothing else right now, starting from the window. */
  selector: string;
  info: ElementInfo;
}

export interface Inspection {
  /** Inspections are snapshots: their refs replace the previous snapshot's. */
  snapshotId: string;
  /** The inspected window; absent when there is none. */
  window?: ElementInfo;
  /** Visible elements in tree order, the window first. */
  elements: InspectedElement[];
  /** The same, as an outline with a selector on every line. */
  text: string;
}

/** One thing a person did while recording (`recorder.poll`). */
export interface RecordedAction {
  action: 'click' | 'fill';
  /** Matched the element, and only it, when the action was seen. */
  selector: string;
  /** The text, for `fill`. */
  value?: string;
  info: ElementInfo;
}

export interface Hello {
  protocolVersion: number;
  driverVersion: string;
  backend: string;
  platform: string;
}

export type ErrorKind =
  | 'invalid_selector' | 'timeout' | 'strict_mode_violation' | 'stale_ref' | 'not_actionable'
  | 'unsupported' | 'backend' | 'invalid_params' | 'method_not_found';

export interface ErrorData {
  kind: ErrorKind;
  candidates?: ElementInfo[];
  hint?: string;
}

export interface Launched {
  pid: number;
  /** The app's first visible window, unless launched with `waitForWindow: false`. */
  window?: ElementInfo;
  /**
   * The launcher handed off to another process: `pid` is that process. When it showed no window
   * before the launch, `app.close` and driver shutdown end it (politely, then forcibly after 2 s).
   * When it was already running, it is left alone and `app.close` refuses it.
   */
  handedOff?: boolean;
}

export interface Closed {
  exitCode: number | null;
}
