import test from 'node:test';
import { Buffer } from 'node:buffer';
import assert from 'node:assert/strict';
import { newPasswordLengthError } from '../src/shared/utils/passwordPolicy.js';

test('new passwords retain the eight UTF-16 code unit minimum', () => {
  assert.match(newPasswordLengthError('1234567'), /8/);
  assert.equal(newPasswordLengthError('12345678'), '');
  assert.equal(newPasswordLengthError('😀'.repeat(4)), '');
});

test('72 UTF-8 bytes are accepted without trimming, composing or truncating', () => {
  for (const prefix of ['a', 'ế', 'e\u0301', '😀']) {
    const value = prefix.repeat(10);
    const boundary = value + 'x'.repeat(72 - Buffer.byteLength(value));
    assert.equal(newPasswordLengthError(boundary.slice(0, -1)), '');
    assert.equal(newPasswordLengthError(boundary), '');
    assert.match(newPasswordLengthError(boundary + ' '), /72 byte/);
  }
});
