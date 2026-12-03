// Checks src/protocol.ts and the methods the TS packages call against
// protocol/pantomima.schema.json, which is generated from the Rust protocol crate (ADR 0002).

import assert from 'node:assert/strict';
import { existsSync, readdirSync, readFileSync } from 'node:fs';
import { dirname, join } from 'node:path';
import { describe, it } from 'node:test';
import { fileURLToPath } from 'node:url';

import ts from 'typescript';

import { PROTOCOL_VERSION } from '../src/protocol.js';

interface JsonSchema {
  $ref?: string;
  type?: string | string[];
  enum?: unknown[];
  const?: unknown;
  oneOf?: JsonSchema[];
  anyOf?: JsonSchema[];
  properties?: Record<string, JsonSchema>;
  required?: string[];
}

interface ProtocolSchema {
  protocolVersion: number;
  methods: Record<string, unknown>;
  $defs: Record<string, JsonSchema>;
}

function repoRoot(): string {
  for (let dir = dirname(fileURLToPath(import.meta.url)); ; dir = dirname(dir)) {
    if (existsSync(join(dir, 'protocol', 'pantomima.schema.json'))) return dir;
    if (dirname(dir) === dir) throw new Error('cannot find protocol/pantomima.schema.json above the tests');
  }
}

const root = repoRoot();
const schema = JSON.parse(readFileSync(join(root, 'protocol', 'pantomima.schema.json'), 'utf8')) as ProtocolSchema;

/** The string values of an enum definition, or undefined when it isn't one. */
function enumValues(def: JsonSchema | undefined): string[] | undefined {
  if (!def) return undefined;
  if (def.enum) return def.enum.map(String);
  if (def.const !== undefined) return [String(def.const)];
  if (def.oneOf && def.oneOf.every((o) => o.const !== undefined || o.enum)) {
    return def.oneOf.flatMap((o) => enumValues(o) ?? []);
  }
  return undefined;
}

function resolve(s: JsonSchema): JsonSchema {
  const name = s.$ref?.replace('#/$defs/', '');
  return name ? (schema.$defs[name] ?? {}) : s;
}

function allowsNull(s: JsonSchema): boolean {
  const types = Array.isArray(s.type) ? s.type : s.type ? [s.type] : [];
  return types.includes('null') || (s.anyOf ?? []).some(allowsNull) || (s.oneOf ?? []).some(allowsNull);
}

// What src/protocol.ts declares.
const source = ts.createSourceFile(
  'protocol.ts',
  readFileSync(join(root, 'packages', 'pantomima', 'src', 'protocol.ts'), 'utf8'),
  ts.ScriptTarget.Latest,
  true,
);
const interfaces = new Map<string, ts.InterfaceDeclaration>();
const aliases = new Map<string, ts.TypeAliasDeclaration>();
for (const stmt of source.statements) {
  if (ts.isInterfaceDeclaration(stmt)) interfaces.set(stmt.name.text, stmt);
  if (ts.isTypeAliasDeclaration(stmt)) aliases.set(stmt.name.text, stmt);
}

/** String literals of a union type, following aliases declared in protocol.ts. */
function literals(node: ts.TypeNode): string[] | undefined {
  if (ts.isLiteralTypeNode(node) && ts.isStringLiteral(node.literal)) return [node.literal.text];
  if (ts.isUnionTypeNode(node)) {
    const parts = node.types.map(literals);
    return parts.every((p) => p) ? parts.flatMap((p) => p!) : undefined;
  }
  if (ts.isTypeReferenceNode(node) && ts.isIdentifier(node.typeName)) {
    const alias = aliases.get(node.typeName.text);
    return alias ? literals(alias.type) : undefined;
  }
  return undefined;
}

function hasNull(node: ts.TypeNode): boolean {
  if (ts.isLiteralTypeNode(node)) return node.literal.kind === ts.SyntaxKind.NullKeyword;
  return ts.isUnionTypeNode(node) && node.types.some(hasNull);
}

const sorted = (xs: Iterable<string>) => [...xs].sort();

describe('protocol.ts against the protocol schema', () => {
  it('speaks the same protocol version', () => {
    assert.equal(PROTOCOL_VERSION, schema.protocolVersion);
  });

  for (const [name, decl] of interfaces) {
    it(`${name} has the fields of the Rust type`, () => {
      const def = schema.$defs[name];
      assert.ok(def, `${name} is not a protocol type; client mirrors must not add shapes of their own`);
      const props = new Map<string, ts.PropertySignature>();
      for (const m of decl.members) {
        if (ts.isPropertySignature(m) && ts.isIdentifier(m.name)) props.set(m.name.text, m);
      }
      assert.deepEqual(sorted(props.keys()), sorted(Object.keys(def.properties ?? {})), `${name}: field names`);

      for (const [field, prop] of props) {
        const want: JsonSchema = def.properties?.[field] ?? {};
        const required = (def.required ?? []).includes(field);
        assert.equal(!prop.questionToken, required, `${name}.${field}: ${required ? 'always sent' : 'optional'}`);
        if (required && prop.type) {
          assert.equal(hasNull(prop.type), allowsNull(want), `${name}.${field}: ${allowsNull(want) ? '' : 'not '}nullable`);
        }
        const values = enumValues(resolve(want));
        if (values && prop.type) {
          const ours = literals(prop.type);
          if (ours) assert.deepEqual(sorted(ours), sorted(values), `${name}.${field}: values`);
        }
      }
    });
  }

  for (const [name, alias] of aliases) {
    const values = enumValues(schema.$defs[name]);
    if (!values) continue;
    it(`${name} has the values of the Rust enum`, () => {
      assert.deepEqual(sorted(literals(alias.type) ?? []), sorted(values));
    });
  }
});

describe('methods the TS packages call', () => {
  const called = new Set<string>();
  const send = /\bsend(?:<[^>]*>)?\(\s*'([A-Za-z.]+)'/g;
  const walk = (dir: string) => {
    for (const entry of readdirSync(dir, { withFileTypes: true })) {
      const path = join(dir, entry.name);
      if (entry.isDirectory()) walk(path);
      else if (entry.name.endsWith('.ts')) for (const m of readFileSync(path, 'utf8').matchAll(send)) called.add(m[1]!);
    }
  };
  for (const pkg of readdirSync(join(root, 'packages'))) {
    const src = join(root, 'packages', pkg, 'src');
    if (existsSync(src)) walk(src);
  }

  it('finds the calls', () => assert.ok(called.has('locator.click'), [...called].join(', ')));

  for (const method of sorted(called)) {
    // `session.*` are answered by the CLI's session relay, not the driver (docs/protocol.md, Sessions).
    if (method.startsWith('session.')) continue;
    it(`${method} is a driver method`, () => assert.ok(method in schema.methods, `${method} is not in the schema`));
  }
});
