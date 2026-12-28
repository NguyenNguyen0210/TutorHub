import React from 'react';
import { cn } from '@/shared/lib/cn';
import Icon from './Icon';

export function Pagination({ page, totalPages, onChange, onPageChange, className }) {
  const handleChange = onPageChange || onChange;
  if (!totalPages || totalPages <= 1) return null;
  const pages = Array.from({ length: totalPages }, (_, i) => i + 1).filter(
    (p) => p === 1 || p === totalPages || Math.abs(p - page) <= 1
  );

  return (
    <nav
      aria-label="Phân trang"
      className={cn('flex items-center justify-center gap-1.5 mt-4', className)}
    >
      <button
        type="button"
        aria-label="Trang trước"
        disabled={page <= 1}
        onClick={() => handleChange?.(page - 1)}
        className="w-11 h-11 sm:w-9 sm:h-9 rounded-brand-md border border-border flex items-center justify-center text-fg-secondary hover:bg-neutral-50 disabled:opacity-40 disabled:cursor-not-allowed transition-colors"
      >
        <Icon name="chevron_left" size="sm" />
      </button>

      {pages.map((p, idx) => {
        const prev = pages[idx - 1];
        const gap = prev && p - prev > 1;
        return (
          <React.Fragment key={p}>
            {gap && <span className="px-1 text-fg-muted">…</span>}
            <button
              type="button"
              aria-label={`Trang ${p}`}
              aria-current={p === page ? 'page' : undefined}
              onClick={() => handleChange?.(p)}
              className={cn(
                'w-11 h-11 sm:w-9 sm:h-9 rounded-brand-md text-body-reg font-semibold transition-colors',
                p === page
                  ? 'bg-brand-primary-600 text-white'
                  : 'border border-border text-fg-secondary hover:bg-neutral-50'
              )}
            >
              {p}
            </button>
          </React.Fragment>
        );
      })}

      <button
        type="button"
        aria-label="Trang sau"
        disabled={page >= totalPages}
        onClick={() => handleChange?.(page + 1)}
        className="w-11 h-11 sm:w-9 sm:h-9 rounded-brand-md border border-border flex items-center justify-center text-fg-secondary hover:bg-neutral-50 disabled:opacity-40 disabled:cursor-not-allowed transition-colors"
      >
        <Icon name="chevron_right" size="sm" />
      </button>
    </nav>
  );
}
