import React from 'react';
import { Outlet } from 'react-router-dom';
import WorkspaceShell from '@/shared/components/layout/WorkspaceShell';

export default function TutorLayout() {
  return (
    <WorkspaceShell userRole="Tutor">
      <Outlet />
    </WorkspaceShell>
  );
}
