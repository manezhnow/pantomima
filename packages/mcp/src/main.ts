#!/usr/bin/env node
import { parseArgs } from 'node:util';

import { StdioServerTransport } from '@modelcontextprotocol/sdk/server/stdio.js';
import type { DriverOptions } from 'pantomima';

import { createServer } from './server.js';

const USAGE = `Usage: pantomima-mcp [--backend auto|mock|windows-uia|macos-ax|linux-atspi] [--fixture PATH] [--driver PATH]

An MCP server over stdio. Add it to your agent, for example:
  claude mcp add pantomima -- npx @pantomima/mcp`;

const { values } = parseArgs({
  options: {
    backend: { type: 'string' },
    fixture: { type: 'string' },
    driver: { type: 'string' },
    help: { type: 'boolean', short: 'h', default: false },
  },
});

if (values.help) {
  console.log(USAGE);
} else {
  const server = createServer({
    driver: {
      backend: values.backend as DriverOptions['backend'],
      fixture: values.fixture,
      driverPath: values.driver,
    },
  });
  const transport = new StdioServerTransport();
  const stop = () => {
    void server.close().finally(() => process.exit(0));
  };
  process.stdin.on('close', stop);
  process.on('SIGINT', stop);
  process.on('SIGTERM', stop);
  await server.connect(transport);
}
