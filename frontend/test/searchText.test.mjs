import test from 'node:test';
import assert from 'node:assert/strict';
import { suggestSubjects, highlightParts } from '../src/features/discovery/utils/searchText.js';

test('subject suggestions prefer prefixes, ignore accents and cap at six', () => {
  const names = ['Kế toán', 'Toán', 'Toán lớp 12', 'Toán 1', 'Toán 2', 'Toán 3', 'Toán 4'];
  const subjects = names.map(name => ({ name }));
  assert.deepEqual(suggestSubjects(subjects, ' TOAN '), names.slice(1));
  assert.deepEqual(suggestSubjects(subjects, ' '), []);
});

test('highlights preserve original text and punctuation', () => {
  assert.deepEqual(highlightParts('Nguyễn Văn An', 'nguyen an'), ['', 'Nguyễn', ' V', 'ăn', ' ', 'An', '']);
  assert.deepEqual(highlightParts('Đo\u0302\u0303 C++', 'do C++'), ['', 'Đo\u0302\u0303', ' ', 'C++', '']);
  assert.deepEqual(highlightParts('C# .NET 100%', '.net %'), ['C# ', '.NET', ' 100', '%', '']);
});
