import { useEffect, useState } from 'react';
import tutorService from '@/features/tutors/api/tutor.service';

export default function useDiscoveryCatalog() {
  const [categories, setCategories] = useState([]);
  const [subjects, setSubjects] = useState([]);

  useEffect(() => {
    let cancelled = false;
    async function load(request, setItems) {
      try {
        const items = await request;
        if (!cancelled) setItems(items);
      } catch (error) {
        if (!cancelled) console.error('Không thể tải danh mục tìm kiếm', error);
      }
    }
    load(tutorService.getCategories(), setCategories);
    load(tutorService.getSubjects({ pageSize: 50 }), setSubjects);
    return () => { cancelled = true; };
  }, []);

  return { categories, subjects };
}
