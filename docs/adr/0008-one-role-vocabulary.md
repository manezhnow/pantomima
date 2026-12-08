# 0008. One ARIA-based role vocabulary for every platform

Status: proposed
Date: 2026-12-08

## Context

UI Automation has control types, macOS Accessibility has roles and subroles, and each toolkit
reports them a little differently (a WPF `DataItem`, an AppKit row, an editable UIA `Document`).
If selectors used native roles, every test and every client would be written per platform, and
the same locator would not move between Windows and macOS.

## Decision

- **Role** is one vocabulary shared by every platform, based on ARIA role names, defined once in the
  protocol. Selectors match roles only from this vocabulary.
- Each platform adapter maps its native roles onto it. A mapping that depends on state (an editable
  document is a `textbox`, a read-only one a `pane`) is the adapter's decision and is written down
  as a platform fact with a test.
- The **Native role** is reported next to the role for debugging. Selectors do not match it.
- A new role is a protocol change.

## Consequences

- One test and one selector run on every platform that presents the same scene.
- Some native distinctions are lost in the shared role; the name, value, states or test id must
  carry them instead.
- Adding a role touches the protocol and every platform adapter's mapping.
