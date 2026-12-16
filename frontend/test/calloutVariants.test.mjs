import test from 'node:test';
import assert from 'node:assert/strict';
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath, URL } from 'node:url';

test('literal Callout variants use the supported semantic tones', () => {
  const variants = ['info', 'success', 'warning', 'danger', 'neutral'];
  const root = fileURLToPath(new URL('../src/', import.meta.url));
  for (const file of readdirSync(root, { recursive: true }).filter(name => name.endsWith('.jsx'))) {
    const source = readFileSync(join(root, file), 'utf8');
    for (const [, tone] of source.matchAll(/<Callout\b[^<>]*?\svariant=["']([^"']+)["']/g)) {
      assert.ok(variants.includes(tone), file + ' unexpected Callout variant ' + tone);
    }
  }
});
