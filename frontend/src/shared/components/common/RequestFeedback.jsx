import { useEffect } from 'react';
import { REQUEST_FEEDBACK_EVENT } from '@/shared/utils/requestFeedback';
import { userFacingError } from '@/shared/utils/userFacingError';
import { useAuthStore } from '@/features/auth/store/authStore';
import { useToast } from '@/shared/components/ui/Toast';

export default function RequestFeedback() {
  const { error: showError } = useToast();

  useEffect(() => {
    const receive = ({ detail }) => {
      if (detail.userId !== (useAuthStore.getState().user?.id ?? null)) return;
      if (detail.status === 'error' && !['inline', 'local'].includes(detail.errorPresentation)) {
        showError(userFacingError(detail.error), 0);
      }
    };
    window.addEventListener(REQUEST_FEEDBACK_EVENT, receive);
    return () => window.removeEventListener(REQUEST_FEEDBACK_EVENT, receive);
  }, [showError]);

  return null;
}
