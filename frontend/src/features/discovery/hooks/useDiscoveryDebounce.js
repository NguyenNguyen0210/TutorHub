import { useEffect, useState } from 'react';

export default function useDiscoveryDebounce(keyword, minPrice, maxPrice, setPageNumber) {
  const [debouncedKeyword, setDebouncedKeyword] = useState(keyword);
  const [debouncedMinPrice, setDebouncedMinPrice] = useState(minPrice);
  const [debouncedMaxPrice, setDebouncedMaxPrice] = useState(maxPrice);
  const pending = keyword !== debouncedKeyword ||
    minPrice !== debouncedMinPrice || maxPrice !== debouncedMaxPrice;

  useEffect(() => {
    if (!pending) return undefined;
    const timer = setTimeout(() => {
      setDebouncedKeyword(keyword);
      setDebouncedMinPrice(minPrice);
      setDebouncedMaxPrice(maxPrice);
      setPageNumber(1);
    }, 300);
    return () => clearTimeout(timer);
  }, [pending, keyword, minPrice, maxPrice, setPageNumber]);

  return {
    pending, debouncedKeyword, setDebouncedKeyword,
    debouncedMinPrice, setDebouncedMinPrice, debouncedMaxPrice, setDebouncedMaxPrice,
  };
}
