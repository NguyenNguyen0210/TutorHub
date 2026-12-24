import { useQuery } from '@tanstack/react-query';
import tutorService from '@/features/tutors/api/tutor.service';
import { discoveryKeys } from '../utils/marketplaceQueries';

const SUBJECTS_PARAMS = { pageSize: 50 };

export default function useDiscoveryCatalog() {
  const categoriesQuery = useQuery({
    queryKey: discoveryKeys.categories(),
    queryFn: ({ signal }) => tutorService.getCategories({ signal }),
    staleTime: 5 * 60 * 1000,
  });

  const subjectsQuery = useQuery({
    queryKey: discoveryKeys.subjects(SUBJECTS_PARAMS),
    queryFn: ({ signal }) => tutorService.getSubjects(SUBJECTS_PARAMS, { signal }),
    staleTime: 5 * 60 * 1000,
  });

  return {
    categories: categoriesQuery.data ?? [],
    subjects: subjectsQuery.data ?? [],
  };
}
