import React, { useId, useState } from 'react';
import PropTypes from 'prop-types';
import { suggestSubjects } from '../utils/searchText';
import HighlightText from './HighlightText';

export default function SearchAutocomplete({ subjects, value, onChange, onSelect, ...props }) {
  const id = useId();
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(-1);
  const options = suggestSubjects(subjects, value);
  const visible = open && options.length > 0;

  function close() {
    setOpen(false);
    setActive(-1);
  }

  function select(name) {
    close();
    onSelect(name);
  }

  function handleKey(event) {
    if (event.nativeEvent.isComposing) return;
    if (event.key === 'Escape' && visible) {
      event.preventDefault();
      close();
    } else if (event.key === 'Enter') {
      if (visible && options[active]) {
        event.preventDefault();
        select(options[active]);
      } else close();
    } else if (options.length && ['ArrowDown', 'ArrowUp'].includes(event.key)) {
      event.preventDefault();
      setOpen(true);
      const step = event.key === 'ArrowDown' ? 1 : -1;
      setActive(active < 0 ? (step > 0 ? 0 : options.length - 1)
        : (active + step + options.length) % options.length);
    }
  }

  return (
    <>
      <input {...props} value={value} maxLength={160} role="combobox" autoComplete="off"
        aria-autocomplete="list" aria-expanded={visible} aria-controls={visible ? id : undefined}
        aria-activedescendant={visible && options[active] ? id + active : undefined}
        onChange={event => { setOpen(true); setActive(-1); onChange(event); }}
        onKeyDown={handleKey} onFocus={() => setOpen(true)} onBlur={close} />
      {visible && (
        <div id={id} role="listbox" aria-label="Gợi ý môn học"
          className="absolute inset-x-0 top-full z-50 mt-2 rounded-xl border border-blue-100 bg-white p-1 text-left text-sm text-slate-900 shadow-lg">
          {options.map((name, index) => (
            <button type="button" tabIndex={-1} key={name} role="option" id={id + index} aria-selected={index === active}
              className={'block w-full cursor-pointer text-left break-words rounded-lg px-4 py-3 hover:bg-blue-50 ' + (index === active ? 'bg-blue-100' : '')}
              onMouseDown={event => event.preventDefault()} onClick={() => select(name)}>
              <HighlightText text={name} keyword={value} />
            </button>
          ))}
        </div>
      )}
    </>
  );
}

SearchAutocomplete.propTypes = {
  subjects: PropTypes.array.isRequired, value: PropTypes.string.isRequired,
  onChange: PropTypes.func.isRequired, onSelect: PropTypes.func.isRequired,
};
