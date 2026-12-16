import React, { useEffect } from 'react';
import { QueryClient, QueryClientProvider } from '@tanstack/react-query';
import { createBrowserRouter, RouterProvider } from 'react-router-dom';
import AppRoutes from './routes/index';
import ScrollToTop from '../shared/components/common/ScrollToTop';
import ErrorBoundary, { PageErrorFallback } from '../shared/components/common/ErrorBoundary';
import NetworkStatus from '../shared/components/common/NetworkStatus';
import { ToastProvider } from '../shared/components/ui/Toast';
import { DialogProvider } from '../shared/components/ui/Dialog';
import { useAuthStore } from '../features/auth/store/authStore';
import RequestFeedback from '../shared/components/common/RequestFeedback';
import NotificationListener from '../features/notifications/components/NotificationListener';

const queryClient = new QueryClient({
  defaultOptions: {
    queries: {
      refetchOnWindowFocus: false,
      retry: (failureCount, error) => failureCount < 1 && ![400, 401, 403, 404, 409, 422].includes(error?.status),
      staleTime: 60000,
    },
  },
});

// A data router lets editors block in-app navigation and browser Back before losing changes.
const router = createBrowserRouter([{ path: '*', element: <><ScrollToTop /><AppRoutes /></>, errorElement: <PageErrorFallback /> }]);

export default function App() {
  useEffect(() => {
    useAuthStore.getState().revalidateSession();
  }, []);

  return (
    <ErrorBoundary>
      <NetworkStatus />
      <QueryClientProvider client={queryClient}>
        <ToastProvider>
          <NotificationListener />
          <RequestFeedback />
          <DialogProvider>
            <RouterProvider router={router} />
          </DialogProvider>
        </ToastProvider>
      </QueryClientProvider>
    </ErrorBoundary>
  );
}
