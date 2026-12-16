import React, { useId, useState } from 'react';
import { cn } from '@/shared/lib/cn';

/**
 * Tabs — điều hướng tab có kiểm soát a11y (role=tablist/tab/tabpanel).
 * `tabs`: [{ key, label, icon?, content }]
 */
export default function Tabs({ tabs = [], defaultKey, value, onChange, className }) {
  const [internal, setInternal] = useState(defaultKey ?? tabs[0]?.key);
  const id = useId();
  const activeIndex = Math.max(0, tabs.findIndex(tab => tab.key === (value ?? internal)));
  const activeTab = tabs[activeIndex];

  const select = (key) => {
    if (value === undefined) setInternal(key);
    if (onChange) onChange(key);
  };

  const navigate = (event, index) => {
    if (event.altKey || event.ctrlKey || event.metaKey) return;
    const count = tabs.length;
    let next;
    switch (event.key) {
      case 'ArrowLeft': next = (index + count - 1) % count; break;
      case 'ArrowRight': next = (index + 1) % count; break;
      case 'Home': next = 0; break;
      case 'End': next = count - 1; break;
      default: return;
    }
    event.preventDefault();
    event.currentTarget.parentElement.children[next].focus();
    if (next !== activeIndex) select(tabs[next].key);
  };

  return (
    <div className={cn('w-full max-w-full min-w-0', className)}>
      <div
        role="tablist"
        className="flex items-center gap-1 border-b border-border overflow-x-auto [scrollbar-width:none] [-ms-overflow-style:none] [&::-webkit-scrollbar]:hidden"
      >
        {tabs.map((t, index) => {
          const isActive = index === activeIndex;
          return (
            <button
              key={t.key}
              role="tab"
              type="button"
              id={`${id}-tab-${index}`}
              tabIndex={isActive ? 0 : -1}
              aria-selected={isActive}
              aria-controls={isActive && activeTab?.content ? `${id}-panel` : undefined}
              onKeyDown={event => navigate(event, index)}
              onClick={() => select(t.key)}
              className={cn(
                'inline-flex items-center gap-2 px-3.5 sm:px-4 py-2 sm:py-2.5 text-[13.5px] sm:text-[14px] font-medium whitespace-nowrap border-b-2 -mb-px shrink-0 transition-colors cursor-pointer',
                'focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-brand-primary-600 rounded-t-brand-sm',
                isActive
                  ? 'border-brand-primary-600 text-brand-primary-700 font-semibold'
                  : 'border-transparent text-fg-secondary hover:text-fg hover:border-neutral-300'
              )}
            >
              {t.icon}
              <span>{t.label}</span>
            </button>
          );
        })}
      </div>
      {activeTab?.content && (
        // Allow keyboard users to reach panels that only contain static content.
        // eslint-disable-next-line jsx-a11y/no-noninteractive-tabindex
        <div role="tabpanel" id={`${id}-panel`} aria-labelledby={`${id}-tab-${activeIndex}`} tabIndex={0} className="pt-4">
          {activeTab.content}
        </div>
      )}
    </div>
  );
}
