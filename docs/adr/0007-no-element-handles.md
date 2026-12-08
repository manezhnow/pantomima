# 0007. No element handles: locators find their element on every call

Status: proposed
Date: 2026-12-08

## Context

Desktop UI changes under a test all the time: a dialog is rebuilt, a list re-virtualizes its rows,
an app replaces a control after a state change. Tools that hand clients a handle to an element
(Selenium's WebElement, FlaUI's AutomationElement) leave each caller to notice that the handle went
stale and to find the element again, and every client language does it differently. Agents need
something shorter than a selector to point at what they just saw.

## Decision

- The protocol has no element handles. A **Locator** is a client object that holds a **Selector**;
  every call sends the selector and the engine finds the element afresh, waiting within the call's
  deadline for exactly one actionable match.
- The only short names for elements are **Refs** (`s3e12`). A ref belongs to one snapshot on one
  connection and fails with `stale_ref` once that connection takes a newer snapshot, instead of
  acting on whatever now sits in that place.
- A platform adapter's node id never crosses the protocol.

## Consequences

- Clients stay thin: no handle lifetimes, no "find again" logic, the same behaviour in every language.
- Each call pays for a lookup. That cost is why tree reads must be cheap (ADR 0006, `ReadSpec`) and
  why `window=` and `app=` parts exist.
- Refs suit agents taking one step at a time; tests use selectors.
