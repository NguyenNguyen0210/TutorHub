import React from 'react';
import { cn } from '@/shared/lib/cn';

export function Spinner({ size = 'md', className, label = 'Đang tải' }) {
  const box = size === 'sm' ? 'w-4 h-4' : size === 'lg' ? 'w-8 h-8' : 'w-6 h-6';
  return (
    <span
      role="status"
      aria-label={label}
      className={cn(
        'inline-block rounded-full border-2 border-brand-primary-600 border-t-transparent animate-spin',
        box,
        className
      )}
    />
  );
}
