import React, { useState } from 'react';
import { createRoot } from 'react-dom/client';
import { Drawer, Modal } from '@/shared/components/ui/Avatar';
import DialogProvider, { useConfirm } from '@/shared/components/ui/Dialog';
import Tabs from '@/shared/components/ui/Tabs';
import Callout from '@/shared/components/ui/Callout';
import ToastProvider from '@/shared/components/ui/Toast';
import DisputeDecisionPanel from '@/features/admin/components/DisputeDecisionPanel';

import { HashRouter, Route, Routes } from 'react-router-dom';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import EnrollmentDetail from '@/features/enrollments/pages/EnrollmentDetail';
import SessionDetail from '@/features/sessions/pages/SessionDetail';
import { useAuthStore } from '@/features/auth/store/authStore';

const tabs = ['One', 'Two', 'Three'].map(label => ({ label, key: label, content: label + ' panel' }));

function Fixture() {
  const [active, setActive] = useState('One');
  const [open, setOpen] = useState(null);
  const confirm = useConfirm();
  return <>
    <Tabs tabs={tabs} value={active} onChange={setActive} />
    <Tabs tabs={tabs} defaultKey="Two" />
    <button onClick={() => setOpen('modal')}>Open modal</button>
    <Modal open={open === 'modal'} title="Modal" onClose={() => setOpen(null)}>
      <button>Last</button><button hidden>Hidden</button><button disabled>Disabled</button>
    </Modal>
    <button onClick={() => setOpen('drawer')}>Open drawer</button>
    <Drawer open={open === 'drawer'} title="Drawer" onClose={() => setOpen(null)}>
      <button onClick={() => confirm({ title: 'Confirm' })}>Ask</button>
    </Drawer>
    {['info', 'success', 'warning', 'danger', 'neutral'].map(tone =>
      <Callout key={tone} variant={tone}>{tone}</Callout>)}
    <ToastProvider>
      <DisputeDecisionPanel id="test-case" gross={500000} onSaved={() => {}} />
    </ToastProvider>
  </>;
}

useAuthStore.setState({ user: { id: 'student', role: 'Student' }, role: 'Student' });
createRoot(document.getElementById('root')).render(
  <DialogProvider>
    <QueryClientProvider client={new QueryClient()}>
      <HashRouter>
        <Routes>
          <Route path="/" element={<Fixture />} />
          <Route path="/enrollments/:id" element={<ToastProvider><EnrollmentDetail /></ToastProvider>} />
          <Route path="/sessions/:id" element={<ToastProvider><SessionDetail /></ToastProvider>} />
        </Routes>
      </HashRouter>
    </QueryClientProvider>
  </DialogProvider>
);
