# Pantomima

Pantomima lets tests, scripts and agents find and operate the elements of real desktop apps
on Windows, macOS and Linux, through each platform's accessibility tree, with the same
behaviour on every platform and from every language.

## Parts of the system

**Driver**:
The process a client talks to; it serves one backend and keeps the state that lives between calls.
_Avoid_: server, agent, daemon

**Engine**:
The platform-neutral behaviour of the driver: matching selectors, waiting, strictness, snapshots, effect checks.
_Avoid_: core (as a concept), runtime

**Backend**:
The adapter to one platform's accessibility API (`windows-uia`, `macos-ax`, `linux-atspi`) or to a fixture tree (`mock`).
_Avoid_: platform driver, provider, adapter

**Protocol**:
The JSON-RPC contract between clients and the driver; the only thing every part shares.
_Avoid_: API (ambiguous with the client API), wire format

**Client**:
A library in one language (TypeScript, .NET, later Python) that speaks the protocol to a driver.
_Avoid_: SDK, binding, wrapper

**Surface**:
A user-facing tool built on the TypeScript client: the CLI, the MCP server, the test runner.
_Avoid_: frontend, client (a surface is not a client)

**Session**:
A driver kept running between commands and shared by many short-lived clients over a per-user socket, so refs and owned apps outlive each client.
_Avoid_: server, daemon

## The desktop's tree

**Element**:
One thing in an app's accessibility tree that a person could see or act on: a window, button, row, menu item.
_Avoid_: node, control, widget, UI object

**Window**:
A top-level element: a window or dialog, including owned dialogs and the popups menus are drawn in.
_Avoid_: root, top-level element, form

**App**:
A running process that owns windows, identified by its pid.
_Avoid_: application, program, process (for the thing under test)

**Owned app**:
An app the driver launched (or took over through a hand-off) and will close when it shuts down.
_Avoid_: managed app, child process

**Detached app**:
An app launched with `detach` that the driver leaves running and never closes.

**Hand-off**:
A launcher that exits or stays idle while another process shows the window, which the driver then treats as the launched app.
_Avoid_: redirect, relaunch

**Role**:
The kind of an element, from one ARIA-based vocabulary shared by every platform.
_Avoid_: type, control type, class

**Native role**:
The kind of an element as its platform reports it, kept for debugging.
_Avoid_: platform role, raw role

**Name**:
An element's accessible name; for a window, its title.
_Avoid_: label, text, caption

**Value**:
An element's current text or setting: a text box's text, a slider's number, a combobox's selected option.

**Test id**:
An identifier the app's developer gave an element for automation (AutomationId, AXIdentifier, accessible-id).
_Avoid_: automation id, identifier, id

**States**:
The flags an element reports: visible, enabled, focused, checked, expanded, selected.

**Bounds**:
Where an element is on screen.
_Avoid_: rect, frame, extents

**Virtualizing container**:
A grid, list or tree that only puts the items on screen into the tree.

**Unrealized item**:
An item of a virtualizing container that exists in the app but is not in the tree until it is scrolled into view.
_Avoid_: virtual item, unbuilt item, not created

## Finding elements

**Selector**:
Text that says which elements to find, as parts joined by `>>` (`window="Untitled" >> role=button[name="Save"]`).
_Avoid_: query, locator (for the string), path, XPath

**Part**:
One step of a selector: a role with attributes, `text=`, `testid=`, `nth=`, `ref=`, `window=` or `app=`.
_Avoid_: segment, clause

**Locator**:
A client object that holds a selector and finds its element afresh on every call.
_Avoid_: element handle, handle, element (for the client object)

**Match**:
An element a selector finds right now.
_Avoid_: hit, result

**Candidates**:
The matches an error reports, so the caller can narrow the selector.

**Strictness**:
The rule that an action needs exactly one match; more than one fails at once with a strict mode violation.
_Avoid_: uniqueness, single-match mode

**Actionable**:
A match is actionable when it is visible and enabled (and, for pointer input, has bounds that are on screen and not covered).
_Avoid_: interactable, ready

**Auto-waiting**:
An action or read waits up to its timeout for exactly one actionable match before it fails.
_Avoid_: retry, polling (which is what assertions do)

**Snapshot**:
An outline of the visible tree in which each element has a ref.
_Avoid_: dump, tree dump

**Ref**:
A short name for an element from the latest snapshot (`s3e12`); it becomes stale when a newer snapshot is taken.
_Avoid_: handle, element id, node id

**Inspection**:
A snapshot of one window that also suggests, for every element, the shortest selector that matches only it.
_Avoid_: explore, picker

**Suggested selector**:
The selector an inspection or recording proposes for an element: unique right now, starting from its window.

## Acting

**Action**:
One thing Pantomima does to one element on request: click, fill, press, select, select option, expand, collapse, or a pointer gesture.
_Avoid_: command, operation, step, interaction

**Pointer gesture**:
An action only a pointer can make: a right, middle, double or triple click, hover, scroll, drag.
_Avoid_: mouse action

**Chord**:
A key with optional modifiers, written like `Mod+Shift+S`; `Mod` is Ctrl, or Cmd on macOS.
_Avoid_: shortcut, hotkey, key combo

**Route**:
How an action reached the app, from least to most intrusive: semantic, background input, foreground input.
_Avoid_: method, strategy, path, mode

**Semantic route**:
An action done through an accessibility action or pattern (Invoke, AXPress, AT-SPI action), without synthesized input.

**Background input**:
Synthesized input delivered to the app without taking focus or moving the cursor.

**Foreground input**:
Synthesized input a person would notice: it takes focus or moves the cursor.

**Effect**:
Whether the tree shows an action worked: confirmed, unverifiable, or suspected no-op.
_Avoid_: result, outcome, verification

**Read-back**:
Reading the element again after an action to decide its effect.

**Refusal**:
A backend failing an action with a reason and a hint instead of guessing, such as declining to click an element that is covered.

## Recording

**Recording**:
Listening to what a person does in any app, to turn it into actions on suggested selectors.

**Recorded action**:
A click or fill a person did while recording, with a suggested selector for its element.
_Avoid_: user event, step, captured action

**Codegen**:
Turning recorded actions into a test script.

## Checking

**Assertion**:
A client-side check that polls the driver until an element is in the expected state or the timeout runs out.
_Avoid_: expectation, check, wait (waiting before actions is auto-waiting)

**Fixture tree**:
A JSON description of a desktop's tree that the mock backend serves.
_Avoid_: mock data

**Test app**:
A small app in one UI toolkit, kept in the repo, that end-to-end tests drive.
_Avoid_: sample app, fixture app

**Dogfood run**:
Driving real third-party apps in a throwaway VM to find where Pantomima fails.
_Avoid_: smoke test, field test

**Experiment**:
A measurement of an idea against the current code on real apps; it never gates a change.
_Avoid_: spike, prototype

## Relationships

- A **Driver** serves exactly one **Backend**; a **Session** keeps one **Driver** for many **Clients**.
- A **Selector** is made of **Parts**; a **Locator** holds one **Selector**.
- An **Action** needs exactly one **Actionable** **Match**; more than one is a strictness failure that lists **Candidates**.
- Every **Action** reports one **Route** and one **Effect**.
- A **Ref** belongs to one **Snapshot** and is valid only while that snapshot is the latest one in its **Driver**.
- An **Inspection** is a **Snapshot**: taking one makes the previous snapshot's refs stale.
- An **App** owns one or more **Windows**; each **Window** is the top of a tree of **Elements**.

## Example dialogue

> **Dev:** "The agent clicked ref `s3e12` and got `stale_ref`."
> **Domain expert:** "Something took a newer **Snapshot** in the same **Driver**, maybe an **Inspection**. Refs only live until the next one. Put a **Selector** in the test and keep refs for an agent's next step."
> **Dev:** "The click came back `suspected_noop` with route `foreground_input`."
> **Domain expert:** "The element had no **Semantic route**, so the pointer clicked it, and the **Read-back** saw no change. Look at the **Effect** before trusting a click."

## Flagged ambiguities

- **Session** meant two things: the relay that keeps a driver running for many clients (`pantomima session start`, `session.*` methods), and the engine's `Session` type, which is one driver's state. OPEN.
- **Fixture** meant three things: the mock backend's JSON tree (`fixtures/*.json`, `--fixture`), the apps in `fixtures/apps`, and what `@pantomima/test` passes to a test body (`desktop`, `app`). Resolved as **Fixture tree** and **Test app**; the runner's meaning is OPEN.
- **Scope** means both the element a snapshot or inspection is limited to (`scope` param) and the TypeScript base class of `Desktop`, `App` and `Locator`. OPEN.
- **Element** vs **node**: the domain word is **Element**; "node" (`NodeId`, `TreeNode`) is only a backend's handle to one.
- **Window** vs **root** vs **top-level element**: all mean **Window** (`Backend::roots`, `windows.list`, `window=`).
- **Unrealized item**: the docs said "realized", "not built" and "not created yet" for the same thing.
- **Action** also named what a person did (`RecordedAction`, the backends' `UserEvent`); that is a **Recorded action**.
- The protocol's `locator.*` methods take a **Selector**, and so does `element.screenshot`; the method nouns don't say consistently what they act on. Renaming is a breaking protocol change. OPEN.
