import React, { lazy, Suspense } from 'react';
import { Routes, Route, Navigate, useParams } from 'react-router-dom';
import ErrorState from '../../shared/components/common/ErrorState';
import { useAuthStore } from '../../features/auth/store/authStore';

// Deep link redirect helpers for notifications and external URLs
function EnrollmentRedirect() {
  const { id } = useParams();
  const { role } = useAuthStore();
  if (role === 'Admin') {
    return <Navigate to={`/admin/enrollments/${id}`} replace />;
  }
  if (role === 'Tutor') {
    return <Navigate to={`/tutor/enrollments/${id}`} replace />;
  }
  return <Navigate to={`/student/enrollments/${id}`} replace />;
}

function SessionRedirect() {
  const { id } = useParams();
  const { role } = useAuthStore();
  if (role === 'Admin') {
    return (
      <div className="flex min-h-screen items-center bg-background px-4 py-12">
        <ErrorState error={{ status: 403 }} backPath="/admin/dashboard" backLabel="Về tổng quan quản trị" />
      </div>
    );
  }
  if (role === 'Tutor') {
    return <Navigate to={`/tutor/sessions/${id}`} replace />;
  }
  return <Navigate to={`/student/sessions/${id}`} replace />;
}

function BookingRedirect() {
  const { id } = useParams();
  return <Navigate to={`/student/bookings/${id}/checkout`} replace />;
}

function SettingsRedirect() {
  const { role } = useAuthStore();
  if (role === 'Tutor') return <Navigate to="/tutor/settings" replace />;
  if (role === 'Admin') return <Navigate to="/admin/settings" replace />;
  return <Navigate to="/student/settings" replace />;
}

// Layouts
import PublicLayout from '../layouts/PublicLayout';
import StudentLayout from '../layouts/StudentLayout';
import TutorLayout from '../layouts/TutorLayout';
import AdminLayout from '../layouts/AdminLayout';
import WorkspaceLayout from '../layouts/WorkspaceLayout';

// Guards
import { RequireAuth, RequireRole, RequireApprovedTutor, GuestGuard } from './RouteGuards';

function loadPage(loader) {
  const Page = lazy(loader);
  return function LazyPage(props) {
    return <Suspense fallback={<div role="status" aria-live="polite" className="mx-auto max-w-[1200px] px-4 py-10 text-sm text-fg-secondary">Đang tải nội dung…</div>}><Page {...props} /></Suspense>;
  };
}

const NotificationTarget = loadPage(() => import('../../features/notifications/pages/NotificationTarget'));
const DisputeDetail = loadPage(() => import('../../features/disputes/pages/DisputeDetail'));
const Login = loadPage(() => import('../../features/auth/pages/Login'));
const Register = loadPage(() => import('../../features/auth/pages/Register'));
const GoogleAuthCallback = loadPage(() => import('../../features/auth/pages/GoogleAuthCallback'));
const ForgotPassword = loadPage(() => import('../../features/auth/pages/ForgotPassword'));
const TutorApplication = loadPage(() => import('../../features/tutor-applications/pages/TutorApplication'));
const Marketplace = loadPage(() => import('../../features/discovery/pages/Marketplace'));
const BecomeTutor = loadPage(() => import('../../features/discovery/pages/BecomeTutor'));
const TutorProfile = loadPage(() => import('../../features/tutors/pages/TutorProfile'));
const ServicesMarketplace = loadPage(() => import('../../features/discovery/pages/ServicesMarketplace'));
const ServiceDetail = loadPage(() => import('../../features/services/pages/ServiceDetail'));
const HowItWorks = loadPage(() => import('../../features/discovery/pages/HowItWorks'));
const BookingCheckout = loadPage(() => import('../../features/checkout/pages/BookingCheckout'));
const PaymentReturn = loadPage(() => import('../../features/checkout/pages/PaymentReturn'));
const StudentDashboard = loadPage(() => import('../../features/bookings/pages/StudentDashboard'));
const StudentWallet = loadPage(() => import('../../features/student-wallets/pages/StudentWallet'));
const StudentWalletTopUp = loadPage(() => import('../../features/student-wallets/pages/StudentWalletTopUp'));
const StudentWalletWithdraw = loadPage(() => import('../../features/student-wallets/pages/StudentWalletWithdraw'));
const EnrollmentDetail = loadPage(() => import('../../features/enrollments/pages/EnrollmentDetail'));
const SessionDetail = loadPage(() => import('../../features/sessions/pages/SessionDetail'));
const DisputeNew = loadPage(() => import('../../features/disputes/pages/DisputeNew'));
const StudentWishlist = loadPage(() => import('../../features/wishlist/pages/StudentWishlist'));
const StudentSchedule = loadPage(() => import('../../features/sessions/pages/StudentSchedule'));
const StudentBookings = loadPage(() => import('../../features/bookings/pages/StudentBookings'));
const StudentReports = loadPage(() => import('../../features/reports/pages/StudentReports'));
const MyDisputes = loadPage(() => import('../../features/disputes/pages/MyDisputes'));
const LegalPolicy = loadPage(() => import('../pages/LegalPolicy'));
const InformationPage = loadPage(() => import('../pages/InformationPage'));
const TutorDashboard = loadPage(() => import('../../features/tutors/pages/TutorDashboard'));
const TutorSchedule = loadPage(() => import('../../features/sessions/pages/TutorSchedule'));
const TutorServices = loadPage(() => import('../../features/services/pages/TutorServices'));
const ServiceCreateWizard = loadPage(() => import('../../features/services/pages/ServiceCreateWizard'));
const ServiceEdit = loadPage(() => import('../../features/services/pages/ServiceEdit'));
const TutorWallet = loadPage(() => import('../../features/tutor-wallets/pages/TutorWallet'));
const TutorWithdraw = loadPage(() => import('../../features/tutor-wallets/pages/TutorWithdraw'));
const Messages = loadPage(() => import('../../features/conversations/pages/Messages'));
const Notifications = loadPage(() => import('../../features/notifications/pages/Notifications'));
const ProfileSettings = loadPage(() => import('../../features/profile/pages/ProfileSettings'));
const NotFound = loadPage(() => import('../pages/NotFound'));
const AdminDashboard = loadPage(() => import('../../features/admin/pages/AdminDashboard'));
const AdminWithdrawals = loadPage(() => import('../../features/admin/pages/AdminWithdrawalRequests'));
const AdminStudentWallets = loadPage(() => import('../../features/admin/pages/AdminStudentWallets'));
const AdminTutorApplications = loadPage(() => import('../../features/admin/pages/AdminPeople').then(module => ({ default: module.AdminApplicationRedirect })));
const AdminStudentWithdrawalRedirect = loadPage(() => import('../../features/admin/pages/AdminPeople').then(module => ({ default: module.AdminStudentWithdrawalRedirect })));
const AdminDisputes = loadPage(() => import('../../features/admin/pages/AdminDisputes'));
const AdminDisputeDetail = loadPage(() => import('../../features/admin/pages/AdminDisputeDetail'));
const AdminUsers = loadPage(() => import('../../features/admin/pages/AdminPeople'));
const AdminCatalog = loadPage(() => import('../../features/admin/pages/AdminCatalog'));
const AdminTransactions = loadPage(() => import('../../features/admin/pages/AdminTransactions'));
const AdminEnrollmentDetail = loadPage(() => import('../../features/admin/pages/AdminEnrollmentDetail'));
const AdminEnrollments = loadPage(() => import('../../features/admin/pages/AdminEnrollments'));
const AdminServices = loadPage(() => import('../../features/admin/pages/AdminServices'));
const AdminConversations = loadPage(() => import('../../features/admin/pages/AdminConversations'));
const AdminRevenue = loadPage(() => import('../../features/admin/pages/AdminRevenue'));
const AdminTrustReports = loadPage(() => import('../../features/admin/pages/AdminTrustReports'));
const AdminAuditLogs = loadPage(() => import('../../features/admin/pages/AdminAuditLogs'));

export default function AppRoutes() {
  return (
    <Routes>
      {/* 1. Public Routes (no auth required) */}
      <Route element={<PublicLayout />}>
        <Route path="/" element={<Marketplace />} />
        <Route path="/tutors" element={<Navigate to="/" replace />} />
        <Route path="/tutors/:id" element={<TutorProfile />} />
        <Route path="/services" element={<ServicesMarketplace />} />
        <Route path="/services/:id" element={<ServiceDetail />} />
        <Route path="/service" element={<Navigate to="/services" replace />} />
        <Route path="/service/:id" element={<ServiceDetail />} />
        <Route path="/how-it-works" element={<HowItWorks />} />
        <Route path="/support" element={<InformationPage kind="support" />} />
        <Route path="/refunds" element={<InformationPage kind="refunds" />} />
        <Route path="/about" element={<InformationPage kind="about" />} />
        <Route path="/terms" element={<LegalPolicy kind="terms" />} />
        <Route path="/privacy" element={<LegalPolicy kind="privacy" />} />
        <Route path="/become-tutor" element={<BecomeTutor />} />

        {/* Protected: requires login */}
        <Route path="/student/bookings/:id/checkout" element={
          <RequireAuth><BookingCheckout /></RequireAuth>
        } />
        <Route path="/payment/return" element={
          <RequireAuth><PaymentReturn /></RequireAuth>
        } />
        <Route path="/tutor/onboarding" element={<Navigate to="/tutor/application" replace />} />
      </Route>

      {/* 2b. Shared workspace routes (Hộp thư, Thông báo) — dùng shell của vai trò
           đang đăng nhập, KHÔNG dùng PublicLayout: trước đây bấm "Tin nhắn" làm
           mất sidebar và hiện topbar công khai lên trên. */}
      <Route path="/app" element={
        <RequireAuth>
          <WorkspaceLayout />
        </RequireAuth>
      }>
        <Route path="messages" element={<Messages />} />
        <Route path="notifications" element={<Notifications />} />
        <Route path="notifications/:id" element={<NotificationTarget />} />
        <Route path="reports" element={<StudentReports />} />
        <Route path="disputes/:id" element={<DisputeDetail />} />
        <Route path="*" element={<NotFound embedded />} />
      </Route>

      {/* 2. Auth Routes */}
      <Route path="/auth/login" element={<GuestGuard><Login /></GuestGuard>} />
      <Route path="/login" element={<Navigate to="/auth/login" replace />} />
      <Route path="/auth/register" element={<GuestGuard><Register /></GuestGuard>} />
      <Route path="/auth/google/callback" element={<GuestGuard><GoogleAuthCallback /></GuestGuard>} />
      <Route path="/auth/forgot-password" element={<GuestGuard><ForgotPassword /></GuestGuard>} />
      <Route path="/forgot-password" element={<Navigate to="/auth/forgot-password" replace />} />
      <Route path="/register" element={<Navigate to="/auth/register" replace />} />

      {/* 3. Student Routes (auth + Student role) */}
      <Route path="/student" element={
        <RequireRole allowedRoles={['Student']}>
          <StudentLayout />
        </RequireRole>
      }>
        <Route path="dashboard" element={<StudentDashboard />} />
        <Route path="schedule" element={<StudentSchedule />} />
        <Route path="bookings" element={<StudentBookings />} />
        <Route path="disputes" element={<MyDisputes />} />
        <Route path="reports" element={<StudentReports />} />
        <Route path="wallet" element={<StudentWallet />} />
        <Route path="wallet/topup" element={<StudentWalletTopUp />} />
        <Route path="wallet/withdraw" element={<StudentWalletWithdraw />} />
        <Route path="enrollments/:id" element={<EnrollmentDetail />} />
        <Route path="sessions/:id" element={<SessionDetail />} />
        <Route path="disputes/new" element={<DisputeNew />} />
        <Route path="wishlist" element={<StudentWishlist />} />
        <Route path="settings" element={<ProfileSettings />} />
        <Route path="profile" element={<Navigate to="/student/settings" replace />} />
        <Route path="*" element={<NotFound embedded />} />
      </Route>

      {/* Applications retain the signed-in role's workspace, including first-time applicants. */}
      <Route path="/tutor/application" element={<RequireAuth><WorkspaceLayout /></RequireAuth>}>
        <Route index element={<TutorApplication />} />
      </Route>

      {/* 4. Tutor Routes (auth + Tutor role) */}
      <Route path="/tutor" element={
        <RequireRole allowedRoles={['Tutor']}>
          <TutorLayout />
        </RequireRole>
      }>
        <Route path="dashboard" element={<TutorDashboard />} />
        <Route path="disputes" element={<MyDisputes />} />
        <Route path="schedule" element={<TutorSchedule />} />
        <Route path="availability" element={<Navigate to="/tutor/schedule" replace />} />
        <Route path="services" element={<TutorServices />} />
        <Route path="services/new" element={<RequireApprovedTutor><ServiceCreateWizard /></RequireApprovedTutor>} />
        <Route path="services/:id/edit" element={<ServiceEdit />} />
        <Route path="enrollments/:id" element={<EnrollmentDetail />} />
        <Route path="wallet" element={<TutorWallet />} />
        <Route path="wallet/withdraw" element={<TutorWithdraw />} />
        <Route path="sessions/:id" element={<SessionDetail />} />
        <Route path="settings" element={<ProfileSettings />} />
        <Route path="profile" element={<Navigate to="/tutor/settings" replace />} />
        <Route path="*" element={<NotFound embedded />} />
      </Route>

      {/* 5. Admin Routes (auth + Admin role) */}
      <Route path="/admin" element={
        <RequireRole allowedRoles={['Admin']}>
          <AdminLayout />
        </RequireRole>
      }>
        <Route path="dashboard" element={<AdminDashboard />} />
        <Route path="student-wallets" element={<AdminStudentWallets />} />
        <Route path="withdrawals" element={<AdminWithdrawals />} />
        <Route path="disputes" element={<AdminDisputes />} />
        <Route path="tutor-applications" element={<AdminTutorApplications />} />
        <Route path="disputes/:id" element={<AdminDisputeDetail />} />
        <Route path="users" element={<AdminUsers />} />
        <Route path="categories" element={<AdminCatalog key="categories" />} />
        <Route path="transactions" element={<AdminTransactions />} />
        <Route path="conversations" element={<AdminConversations />} />
        <Route path="revenue" element={<AdminRevenue />} />
        <Route path="enrollments" element={<AdminEnrollments />} />
        <Route path="services" element={<AdminServices />} />
        <Route path="enrollments/:id" element={<AdminEnrollmentDetail />} />
        <Route path="subjects" element={<AdminCatalog key="subjects" />} />
        <Route path="trust-reports" element={<AdminTrustReports />} />
        <Route path="trust-reports/:id" element={<AdminTrustReports />} />
        <Route path="audit-logs" element={<AdminAuditLogs />} />
        <Route path="settings" element={<ProfileSettings />} />
        <Route path="profile" element={<Navigate to="/admin/settings" replace />} />
        <Route path="*" element={<NotFound embedded />} />
      </Route>

      {/* Deep Link Redirections (from notifications & external URLs) */}
      <Route path="/admin/student-topups" element={<RequireRole allowedRoles={['Admin']}><Navigate to="/admin/student-wallets" replace /></RequireRole>} />
      <Route path="/admin/student-withdrawals" element={<RequireRole allowedRoles={['Admin']}><AdminStudentWithdrawalRedirect /></RequireRole>} />
      <Route path="/enrollments/:id" element={<RequireAuth><EnrollmentRedirect /></RequireAuth>} />
      <Route path="/sessions/:id" element={<RequireAuth><SessionRedirect /></RequireAuth>} />
      <Route path="/bookings/:id" element={<RequireAuth><BookingRedirect /></RequireAuth>} />
      <Route path="/settings" element={<RequireAuth><SettingsRedirect /></RequireAuth>} />
      <Route path="/profile" element={<RequireAuth><SettingsRedirect /></RequireAuth>} />
      <Route path="/chat/:id" element={<RequireAuth><Navigate to="/app/messages" replace /></RequireAuth>} />
      <Route path="/chat" element={<RequireAuth><Navigate to="/app/messages" replace /></RequireAuth>} />

      {/* 404 Fallback */}
      <Route path="*" element={<NotFound />} />
    </Routes>
  );
}
