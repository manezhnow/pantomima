# Pantomima

Pantomima lets tests, scripts and agents find and operate the elements of real desktop apps
on Windows and macOS, only through each operating system's accessibility tree, with the same
behaviour on every platform and from every language.

This glossary uses the language of version E (ADR 0006, target architecture of Pantomima E).
Where version D's code says something else, the term lists D's word under _Avoid_.

## Parts of the system

**Driver**:
The process clients talk to; it puts the engine, one platform adapter and the transports together.
_Avoid_: server, agent, daemon

**Engine**:
The part of the driver that decides: matching selectors, strictness, auto-waiting, effect checks, assertions, snapshots.
_Avoid_: core (as a concept), runtime, session (D's name for the engine's state)

**Platform**:
The operating system's accessibility API and input, as the engine sees it through one interface.
_Avoid_: OS layer

**Platform adapter**:
The code that implements the platform interface for one OS (Windows UI Automation, macOS Accessibility) or for the scene (mock).
_Avoid_: backend (D's word), provider, platform driver

**Capability**:
An optional ability of a platform adapter (pointer, keyboard, scroll, items, capture, events) that it declares up front, so a missing one is `unsupported` before any waiting.
_Avoid_: feature, support flag

**Protocol**:
The JSON-RPC contract between clients and the driver, plus the selector language and the snapshot text format.
_Avoid_: API (ambiguous with a client's API), wire format

**Client**:
A library in one language (.NET, TypeScript, later Python) that speaks the protocol to a driver.
_Avoid_: SDK, binding, wrapper

**Surface**:
A user-facing tool built on the TypeScript client: the CLI, the MCP server, the test runner.
_Avoid_: frontend, client (a surface is not a client)

**Session**:
A driver kept running and reachable over a local socket, so many short-lived clients (CLI commands, an MCP server) share it and its owned apps.
_Avoid_: server, daemon, relay

**Connection**:
One client's link to a driver; refs belong to a connection.

## The desktop's tree

**Element**:
One thing in an app's accessibility tree that a person could see or act on: a window, button, row, menu item.
_Avoid_: node, control, widget, UI object, element info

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

**Busy app**:
An app that does not answer accessibility calls for now; the engine retries it instead of treating its elements as gone.
_Avoid_: hung, frozen, gone (which means the element no longer exists)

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
An identifier the app's developer gave an element for automation (AutomationId, AXIdentifier).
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
_Avoid_: virtual item, not built, not created yet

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
An action or read waits, within its deadline, for exactly one actionable match before it fails.
_Avoid_: retry, polling

**Deadline**:
The moment a call must finish by, from its timeout; every wait inside the call stays within it.
_Avoid_: per-step timeout, settle time

**Scope**:
The element a snapshot or inspection is limited to.
_Avoid_: root, context (and not the name of a client base class)

**Snapshot**:
An outline of the visible tree in which each element has a ref.
_Avoid_: dump, tree dump

**Ref**:
A short name for an element from the latest snapshot on a connection (`s3e12`); it becomes stale when that connection takes a newer snapshot.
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
A key with optional modifiers, written like `Mod+Shift+S`; `Mod` is Ctrl on Windows and Cmd on macOS.
_Avoid_: shortcut, hotkey, key combo

**Route**:
How an action reached the app, from least to most intrusive: semantic, background input, foreground input.
_Avoid_: method, strategy, path, mode

**Semantic route**:
An action done through an accessibility action or pattern (Invoke, AXPress), without synthesized input.

**Background input**:
Synthesized input delivered to the app without taking focus or moving the cursor.

**Foreground input**:
Synthesized input a person would notice: it takes focus or moves the cursor.

**Proof**:
What the tree should show if an action worked, as the platform adapter states it when it delivers the action.
_Avoid_: expectation (that is an assertion's), check

**Effect**:
The engine's verdict on an action after reading the tree back: confirmed, unverifiable, or suspected no-op.
_Avoid_: result, outcome, verification

**Read-back**:
Reading the element again after an action to decide its effect against the proof.

**Refusal**:
A failed action with a reason and a hint instead of a guess, such as declining to click an element that is covered.

**Focused window**:
The window that has the keyboard focus. Keys go only there: keys for an app whose window does not have it are a refusal (`not_focused`), never sent to whatever is in front.
_Avoid_: active window, front app (the foreground is also about the cursor, `system.foreground`)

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
A check that the engine waits on, within the deadline, until an element is in the expected state (`locator.expect`).
_Avoid_: client-side polling, check, wait (waiting before actions is auto-waiting)

**Scene**:
The one UI layout, with the same roles and test ids, that every test app and the mock present, so one test runs on each of them.
_Avoid_: sample UI, demo window

**Test app**:
The scene built in one UI toolkit (WPF, AppKit), kept in the repo, that end-to-end tests drive.
_Avoid_: sample app, fixture app

**Fixture tree**:
A JSON description of a desktop's tree, such as the scene, that the mock platform adapter serves.
_Avoid_: mock data, fixture (that word belongs to the test runner)

**Fixture**:
Something the test runner sets up for a test body and tears down after it, such as `desktop` or `app`.
_Avoid_: setup, context

**Contract suite**:
The tests every platform adapter, the mock included, must pass on the scene.
_Avoid_: e2e suite, conformance tests

**Platform fact**:
A recorded, tested fact about how one platform behaves, with an id the test that checks it names.
_Avoid_: quirk, deviation, workaround

**Dogfood run**:
Driving real third-party apps in a throwaway VM to find where Pantomima fails.
_Avoid_: smoke test, field test

**Experiment**:
A measurement of an idea against the current code on real apps; it never gates a change.
_Avoid_: spike, prototype

## Relationships

- A **Driver** holds one **Engine** and one **Platform adapter**; a **Session** is a **Driver** that many **Connections** share.
- A **Platform adapter** declares its **Capabilities** and passes the **Contract suite** for each one it declares.
- A **Selector** is made of **Parts**; a **Locator** holds one **Selector**.
- An **Action** needs exactly one **Actionable** **Match**; more than one is a strictness failure that lists **Candidates**.
- The **Platform adapter** delivers an **Action** by one **Route** and states its **Proof**; the **Engine** alone waits and decides the **Effect**.
- A **Ref** belongs to one **Snapshot** on one **Connection**, and is valid only while that snapshot is the connection's latest.
- An **Inspection** is a **Snapshot**: taking one makes the previous snapshot's refs stale.
- An **App** owns one or more **Windows**; each **Window** is the top of a tree of **Elements**.
- Every **Test app** and the mock present the same **Scene**.

## Example dialogue

> **Dev:** "The agent clicked ref `s3e12` and got `stale_ref`."
> **Domain expert:** "Something on the same **Connection** took a newer **Snapshot**, maybe an **Inspection**. Refs only live until the next one. Put a **Selector** in the test and keep refs for an agent's next step."
> **Dev:** "The click came back `suspected_noop` with route `foreground_input`."
> **Domain expert:** "The element had no **Semantic route**, so the engine clicked it with the pointer, and the **Read-back** never saw the **Proof**. Look at the **Effect** before trusting a click."

## Flagged ambiguities

- **Session** meant both the relay behind `pantomima session start` and D's engine type `Session` (one driver's state). Resolved: **Session** is only the shared driver; the engine's state is the **Engine**.
- **Fixture** meant the mock's JSON tree, the apps in `fixtures/apps`, and what the test runner passes to a test body. Resolved: **Fixture tree**, **Test app**, and **Fixture** for the runner only.
- **Scope** meant both the `scope` parameter and D's TypeScript base class of `Desktop`, `App` and `Locator`. Resolved: **Scope** is only the parameter.
- **Unrealized item**: D's docs said "realized", "not built" and "not created yet" for the same thing. Resolved: **Unrealized item**.
- **Backend** (D) is a **Platform adapter** (E).
- **Element** vs **node**: the domain word is **Element**; a node id is only a platform adapter's handle to one. D's `ElementInfo` is E's **Element**.
- **Window** vs **root** vs **top-level element**: all mean **Window**.
- **Action** also named what a person did (`RecordedAction`, D's `UserEvent`); that is a **Recorded action**.
- D's protocol named methods that take a selector both `locator.*` and `element.screenshot`. Resolved for E: every such method is `locator.*`, including `locator.screenshot`.
