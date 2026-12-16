import test from 'node:test';
import assert from 'node:assert/strict';
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath, URL } from 'node:url';
import icons, { resolveIconName } from '../src/shared/lib/iconMap.js';
import registry, { getLucideIcon } from '../src/shared/lib/lucideRegistry.js';

test('literal Icon names resolve through the mapping and the registered Lucide components', () => {
  const root = fileURLToPath(new URL('../src/', import.meta.url));
  for (const file of readdirSync(root, { recursive: true }).filter(name => name.endsWith('.jsx'))) {
    const source = readFileSync(join(root, file), 'utf8');
    for (const [, name] of source.matchAll(/<Icon\b[^<>]*?\sname=["']([^"']+)["']/g)) {
      assert.ok(Object.hasOwn(icons, name), file + ' missing mapping for ' + name);
      const mapped = resolveIconName(name);
      assert.ok(registry[mapped], file + ' missing Lucide icon ' + mapped);
      assert.equal(getLucideIcon(mapped), registry[mapped]);
    }
  }
});
