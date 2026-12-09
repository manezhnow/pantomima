# 0001. The protocol is the only contract

Status: superseded by [0001-E](0001-E-protocol-is-the-contract.md)
Date: 2026-12-02

## Context

Pantomima has one engine (Rust) and several front ends: the TypeScript client and the CLI, MCP
server and assertions built on it, a .NET client, and a Python client later. Each is written
by a different person or agent, often in parallel. The only thing they all share is the
JSON-RPC protocol the driver speaks over stdio. If each front end grows its own idea of the
shapes, they drift apart quietly until a field means different things in different languages.

## Decision

- `crates/pantomima-protocol` defines every type that crosses the wire. It is the source of
  truth; every client keeps a mirror and nothing else.
- A wire change touches, in one PR: the Rust types, every client mirror
  (`packages/pantomima/src/protocol.ts`, `clients/dotnet/src/Pantomima/Protocol.cs`, ...) and
  `docs/protocol.md`.
- Additive changes keep `PROTOCOL_VERSION`: a new method, a new optional field, a new enum
  value. Clients must tolerate unknown fields and unknown enum values. Removing, renaming or
  changing the meaning of anything bumps it, and `hello` lets a client refuse a driver it
  doesn't understand.
- Naming: methods `noun.verb` in camelCase, fields camelCase, enum values snake_case.
- Method params and results belong in the protocol crate too. Today some live in the driver
  (`SelectorParams`, `LaunchParams`, `Launched`, `Closed`); they move as part of
  [0002](0002-protocol-schema-and-codegen.md).

## Consequences

- Clients can be written and tested against the mock backend without reading engine code.
- Wire changes are a bit more work, and reviews of protocol divergence are blocking.
- The manual mirrors are the weak spot until 0002 lands.
