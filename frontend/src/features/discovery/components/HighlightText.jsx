import React from 'react';
import PropTypes from 'prop-types';
import { highlightParts } from '../utils/searchText';

export default function HighlightText({ text = '', keyword }) {
  return highlightParts(text, keyword).map((part, i) => i % 2
    ? <mark key={i} className="rounded-sm bg-amber-100 text-inherit">{part}</mark>
    : part);
}

HighlightText.propTypes = { text: PropTypes.string, keyword: PropTypes.string.isRequired };
