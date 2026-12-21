export function normalizeSearch(text) {
  return text.normalize('NFD').replace(/\p{M}/gu, '').replace(/đ/gi, 'd').toLowerCase();
}

export function suggestSubjects(subjects, value) {
  const query = normalizeSearch(value.trim());
  if (!query) return [];
  const prefix = [];
  const partial = [];
  for (const { name } of subjects) {
    const index = normalizeSearch(name).indexOf(query);
    if (index === 0) prefix.push(name);
    else if (index > 0) partial.push(name);
    if (prefix.length === 6) break;
  }
  return prefix.concat(partial).slice(0, 6);
}

// Map normalized offsets back to original text, including decomposed accents.
export function highlightParts(text, keyword) {
  const tokens = normalizeSearch(keyword).split(/\s+/).filter(Boolean);
  if (!tokens.length || tokens.length > 8) return [text];
  const offsets = [];
  let normalized = '';
  for (const match of text.matchAll(/\P{M}\p{M}*/gu)) {
    const part = normalizeSearch(match[0]);
    normalized += part;
    for (let i = 0; i < part.length; i++) offsets.push(match.index);
  }
  offsets.push(text.length);
  const parts = [];
  let start = 0;
  for (let i = 0; i < normalized.length; i++) {
    const length = Math.max(...tokens.map(t => normalized.startsWith(t, i) ? t.length : 0));
    if (!length) continue;
    parts.push(text.slice(start, offsets[i]), text.slice(offsets[i], offsets[i + length]));
    start = offsets[i + length];
    i += length - 1;
  }
  return [...parts, text.slice(start)];
}
