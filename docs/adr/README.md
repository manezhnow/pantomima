# Architecture decision records

Short notes on decisions that shape the code, so later changes can follow them or knowingly
replace them. [ARCHITECTURE.md](../../ARCHITECTURE.md) is the summary; these say why.

| # | Decision | Status |
| --- | --- | --- |
| [0001](0001-protocol-is-the-contract.md) | The JSON-RPC protocol is the only contract between clients and the driver | Superseded by 0001-E |
| [0001-E](0001-E-protocol-is-the-contract.md) | Протокол — единственный контракт; источник правды — реестр методов в `Pantomima.Protocol` | Accepted |
| [0002](0002-protocol-schema-and-codegen.md) | Generate a JSON Schema from the Rust protocol types and check every client against it | Superseded by 0002-E |
| [0002-E](0002-E-protocol-schema-from-registry.md) | JSON-схема протокола E строится из реестра и проверяется в CI | Accepted |
| [0003](0003-engine-owns-behaviour.md) | The engine owns behaviour; backends only read their tree and perform one action | Accepted, partly superseded by 0005 |
| [0004](0004-thin-clients-with-parity.md) | Clients are thin, behave the same, and keep feature parity visible | Accepted |
| [0005](0005-batched-tree-reads-and-chords-in-core.md) | Backends read whole subtrees in one call; key chords are parsed in core | Accepted; engine and mock read subtrees, chords parsed in core |
| [0006](0006-target-architecture-e.md) | Target architecture of Pantomima E: hexagonal with a functional core, full .NET 10 based on spike N | Accepted |
| [0007](0007-no-element-handles.md) | No element handles: locators find their element on every call; refs live until the next snapshot | Proposed |
| [0008](0008-one-role-vocabulary.md) | One ARIA-based role vocabulary for every platform; native roles only for debugging | Proposed |
| [0009](0009-release-gates.md) | Гейты релиза 0.1.0: одинаковые на Windows и macOS, два пути (UI-тест живым указателем и агент), когда обязательны | Accepted |

## Writing one

Copy this, number it next, keep it under a page:

```markdown
# NNNN. Title in a few words

Status: proposed | accepted | superseded by NNNN
Date: YYYY-MM-DD

## Context
What forces the decision.

## Decision
What we do, stated as rules someone can check in a review.

## Consequences
What gets easier, what gets harder, what follow-up work it creates.
```

Changing a decision means a new ADR that supersedes the old one, not an edit to history.
