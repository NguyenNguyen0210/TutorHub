import React, { useState } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQueryClient } from '@tanstack/react-query';
import { useAuthStore } from '@/features/auth/store/authStore';
import { intentSlot } from '@/shared/api/financialRecovery';
import { useFinancialRequest } from '@/shared/hooks/useIdempotencyKey';
import { userFacingError } from '@/shared/utils/userFacingError';
import { invalidateStudentWallet } from '@/features/student-wallets/hooks/useStudentWallet';
import { invalidateTutorWallet } from '@/features/tutor-wallets/hooks/useTutorWallet';
import Button from '../ui/Button';

export default function WithdrawalRecovery({ operation, disabled }) {
  const owner = useAuthStore(state => state.user?.id ?? state.user?.userId);
  const queryClient = useQueryClient();
  const run = useFinancialRequest();
  const navigate = useNavigate();
  const [checking, setChecking] = useState(false);
  const [message, setMessage] = useState('');
  if (!owner || !sessionStorage.getItem(intentSlot(owner, operation))) return null;

  async function check() {
    setChecking(true);
    const ownerId = owner;
    try {
      const result = await run(operation, null, null, '/wallets/me/withdrawals');
      if (result?.id) {
        if (operation === 'student-withdraw') {
          await invalidateStudentWallet(queryClient, ownerId);
        } else {
          await invalidateTutorWallet(queryClient, ownerId);
        }
        const path = operation === 'student-withdraw' ? '/student/wallet?tab=withdrawals&' : '/tutor/wallet?';
        navigate(path + 'recordId=' + result.id);
      }
    } catch (error) {
      setMessage(userFacingError(error));
    } finally {
      setChecking(false);
    }
  }

  return <div className="space-y-2">
    <Button type="button" variant="outline" disabled={disabled || checking} onClick={check}>Kiểm tra yêu cầu rút tiền trước</Button>
    {message && <p role="status">{message}</p>}
  </div>;
}
