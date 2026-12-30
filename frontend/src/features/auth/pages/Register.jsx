import { userFacingError } from '@/shared/utils/userFacingError';
import { newPasswordLengthError } from '@/shared/utils/passwordPolicy';
import React, { useRef, useState } from 'react';
import { useLocation, useNavigate, Link } from 'react-router-dom';
import {
  GraduationCap,
  User,
  Mail,
  Phone,
  Lock,
  Eye,
  EyeOff,
  ArrowRight,
  AlertCircle,
} from 'lucide-react';
import { cn } from '@/shared/lib/cn';
import { useToast } from '@/shared/components/ui/Toast';
import { useAuthStore } from '@/features/auth/store/authStore';
import GoogleSignInSection from '@/features/auth/components/GoogleSignInSection';
import AuthHeader from '@/shared/components/layout/AuthHeader';
import Button from '@/shared/components/ui/Button';
import { getAuthReturnUrl } from '@/shared/utils/authRedirect';

export default function Register() {
  const toast = useToast();
  const location = useLocation();
  const navigate = useNavigate();
  const authLinkState = { returnUrl: getAuthReturnUrl(location) };
  const { registerWithCredentials } = useAuthStore();

  const [selectedRole, setSelectedRole] = useState('Student');
  const isTutor = selectedRole === 'Tutor';
  const [fullName, setFullName] = useState('');
  const [email, setEmail] = useState('');
  const [phoneNumber, setPhoneNumber] = useState('');
  const [password, setPassword] = useState('');
  const [showPassword, setShowPassword] = useState(false);
  const [agreeTerms, setAgreeTerms] = useState(false);
  const [fieldErrors, setFieldErrors] = useState({});
  const [loading, setLoading] = useState(false);
  const submitting = useRef(false);
  const [submitError, setSubmitError] = useState('');

  // Xóa lỗi inline của trường khi người dùng nhập liệu lại
  const clearFieldError = (field) => {
    if (fieldErrors[field]) {
      setFieldErrors((prev) => {
        const updated = { ...prev };
        delete updated[field];
        return updated;
      });
    }
  };

  // Điều hướng bằng bàn phím cho Radio Group vai trò (WAI-ARIA Radio Group Pattern)
  const handleRoleKeyDown = (e) => {
    if (e.key === 'ArrowRight' || e.key === 'ArrowDown' || e.key === 'ArrowLeft' || e.key === 'ArrowUp') {
      e.preventDefault();
      setSelectedRole((prev) => (prev === 'Student' ? 'Tutor' : 'Student'));
    }
  };

  // Chuẩn hóa và xác thực dữ liệu đầu vào
  const validateForm = () => {
    const errors = {};
    const normalizedName = fullName.trim();
    const normalizedEmail = email.trim();
    const rawPhone = phoneNumber.trim().replace(/[\s\-.]/g, '');

    if (!normalizedName) {
      errors.fullName = 'Vui lòng nhập họ và tên của bạn.';
    }

    if (!normalizedEmail) {
      errors.email = 'Vui lòng nhập địa chỉ email.';
    } else {
      const emailRegex = /^[^\s@]+@[^\s@]+\.[^\s@]+$/;
      if (!emailRegex.test(normalizedEmail)) {
        errors.email = 'Địa chỉ email không hợp lệ (VD: example@gmail.com).';
      }
    }

    let normalizedPhone = '';
    if (rawPhone) {
      const vnPhoneRegex = /^(0|\+84|84)(3|5|7|8|9)[0-9]{8}$/;
      if (!vnPhoneRegex.test(rawPhone)) {
        errors.phoneNumber = 'Số điện thoại không hợp lệ (VD: 0912345678).';
      } else {
        if (rawPhone.startsWith('+84')) {
          normalizedPhone = '0' + rawPhone.slice(3);
        } else if (rawPhone.startsWith('84') && rawPhone.length === 11) {
          normalizedPhone = '0' + rawPhone.slice(2);
        } else {
          normalizedPhone = rawPhone;
        }
      }
    }

    const passwordError = password ? newPasswordLengthError(password) : 'Vui lòng nhập mật khẩu.';
    if (passwordError) errors.password = passwordError;

    if (!agreeTerms) {
      errors.agreeTerms = 'Vui lòng đồng ý với Điều khoản sử dụng và Chính sách bảo mật.';
    }

    setFieldErrors(errors);

    return {
      isValid: Object.keys(errors).length === 0,
      errors,
      normalizedName,
      normalizedEmail,
      normalizedPhone,
    };
  };

  const handleSubmit = async (e) => {
    e.preventDefault();

    // Guard: ngăn gửi yêu cầu trùng lặp khi đang xử lý
    if (submitting.current || loading) return;
    setSubmitError('');

    const { isValid, normalizedName, normalizedEmail, normalizedPhone } = validateForm();

    if (!isValid) {
      return;
    }

    submitting.current = true;
    setSubmitError('');
    try {
      setLoading(true);

      // Gửi dữ liệu đã được trim và chuẩn hóa đồng nhất
      await registerWithCredentials(
        normalizedEmail,
        password,
        normalizedName,
        normalizedPhone,
        selectedRole
      );

      toast.success('Tạo tài khoản thành công. Vui lòng đăng nhập để tiếp tục.');
      navigate('/auth/login', { replace: true, state: authLinkState });
    } catch (err) {
      console.error('Đăng ký tài khoản thất bại:', err);
      if (err?.kind === 'timeout') {
        const message = userFacingError(err);
        setSubmitError(message);
        return;
      }

      let displayError = 'Đăng ký không thành công. Vui lòng kiểm tra lại thông tin và thử lại.';
      const specificError = err?.errors?.[0] || err?.message;

      // 1. Ánh xạ lỗi từ Backend (FluentValidation hoặc Conflict 409) vào đúng ô input trên form
      const backendFieldErrors = {};
      const allErrors = Array.isArray(err?.errors) && err.errors.length > 0
        ? err.errors
        : (typeof specificError === 'string' ? [specificError] : []);

      if (err?.status === 409 || err?.kind === 'conflict') {
        displayError = 'Email này đã được đăng ký tài khoản. Vui lòng sử dụng email khác hoặc đăng nhập.';
        backendFieldErrors.email = 'Email này đã được đăng ký tài khoản.';
      }

      allErrors.forEach((errorMsg) => {
        if (typeof errorMsg !== 'string') return;
        const lower = errorMsg.toLowerCase();

        if (lower.includes('email') || lower.includes('already exists') || lower.includes('đã được') || lower.includes('duplicate')) {
          backendFieldErrors.email = (lower.includes('already exists') || lower.includes('đã được') || lower.includes('duplicate'))
            ? 'Email này đã được đăng ký tài khoản.'
            : errorMsg;
          if (lower.includes('already exists') || lower.includes('đã được') || lower.includes('duplicate')) {
            displayError = 'Email này đã được đăng ký tài khoản. Vui lòng sử dụng email khác hoặc đăng nhập.';
          }
        } else if (lower.includes('phone') || lower.includes('thoại')) {
          backendFieldErrors.phoneNumber = errorMsg;
        } else if (lower.includes('password') || lower.includes('mật khẩu')) {
          backendFieldErrors.password = errorMsg;
        } else if (lower.includes('fullname') || lower.includes('full name') || lower.includes('họ và tên') || lower.includes('name is required')) {
          backendFieldErrors.fullName = errorMsg;
        }
      });

      if (Object.keys(backendFieldErrors).length > 0) {
        setFieldErrors((prev) => ({ ...prev, ...backendFieldErrors }));
      }

      // 2. Xác định thông báo thân thiện hiển thị trên Toast
      if (displayError === 'Đăng ký không thành công. Vui lòng kiểm tra lại thông tin và thử lại.' && typeof specificError === 'string') {
        if (
          !specificError.includes('Exception') &&
          !specificError.includes('at ') &&
          !specificError.includes('System.') &&
          specificError.length < 150
        ) {
          displayError = specificError;
        }
      }

      // Field errors already explain what to fix; reserve the summary for other failures.
      setSubmitError(Object.keys(backendFieldErrors).length ? '' : userFacingError(err, displayError));
    } finally {
      submitting.current = false;
      setLoading(false);
    }
  };


  return (
    <div className="min-h-screen flex flex-col bg-canvas text-fg selection:bg-brand-primary-100 selection:text-brand-primary-800">
      {/* Focused Auth Header */}
      <AuthHeader mode="register" showAction={false} />

      {/* Main Content Area */}
      <main className="flex-1 w-full max-w-[1360px] mx-auto px-4 sm:px-10 pt-2 sm:pt-6 pb-8 sm:pb-10 flex items-start lg:items-center">
        <div className="w-full grid grid-cols-1 lg:grid-cols-[1.12fr_0.88fr] gap-8 lg:gap-12 items-center">
          {/* Left Column: Marketing Message & Dynamic Illustration (desktop 2-column only) */}
          <section className="hidden lg:flex flex-col justify-center">
            {/* Tag Pill */}
            <div className="inline-flex items-center px-3 py-1 rounded-full bg-brand-primary-50 text-brand-primary-700 text-[11px] sm:text-[11.5px] font-semibold mb-3.5 border border-brand-primary-100/60 w-fit transition-all">
              {isTutor ? 'Gia nhập đội ngũ gia sư' : 'Dành cho học viên'}
            </div>

            {/* Headline */}
            <p className="text-[36px] sm:text-[42px] font-bold text-fg leading-[1.14] tracking-[-1px] transition-all">
              {isTutor ? (
                <>
                  Biến kiến thức của bạn <br />
                  <span className="text-brand-primary-600">thành giá trị thực</span>
                </>
              ) : (
                <>
                  Bắt đầu hành trình <br />
                  <span className="text-brand-primary-600">học tập tốt hơn</span>
                </>
              )}
            </p>

            {/* Description */}
            <p className="mt-3 text-[14px] sm:text-[14.5px] text-fg-secondary max-w-lg leading-relaxed transition-all">
              {isTutor
                ? 'Đăng ký trở thành gia sư trên TutorHub để chia sẻ kiến thức, tự do sắp xếp lịch dạy và tạo nguồn thu nhập linh hoạt, bền vững.'
                : 'Tạo tài khoản TutorHub để kết nối với những gia sư chất lượng, khám phá khoá học phù hợp và chạm tới mục tiêu của bạn.'}
            </p>

            {/* Dòng đặc quyền / cam kết cốt lõi tinh gọn (không đẩy ảnh xuống quá thấp) */}
            <div className="mt-4 flex flex-wrap items-center gap-x-2 gap-y-1.5 text-[12px] font-semibold text-fg-secondary sm:text-[12.5px]">
              <span>{isTutor ? 'Đặc quyền:' : 'Cam kết:'}</span>
              <span className="text-neutral-800">{isTutor ? 'Tự đặt học phí' : 'Hồ sơ đã phê duyệt'}</span>
              <span className="text-brand-primary-300" aria-hidden="true">•</span>
              <span className="text-neutral-800">{isTutor ? 'Linh hoạt lịch dạy' : 'Tiến độ minh bạch'}</span>
              <span className="text-brand-primary-300" aria-hidden="true">•</span>
              <span className="text-neutral-800">{isTutor ? 'Bảo vệ thanh toán 12h' : "Học phí được giữ an toàn"}</span>
            </div>

            {/* Illustration integrated seamlessly into background like hero sections */}
            <div className="relative mt-5 sm:mt-6 max-w-[520px] w-full select-none flex items-center justify-center">
              {/* Ambient radial halo glow behind illustration */}
              <div
                className={cn(
                  'pointer-events-none absolute left-1/2 top-1/2 -z-0 h-[320px] w-[320px] sm:h-[380px] sm:w-[380px] -translate-x-1/2 -translate-y-1/2 rounded-full blur-3xl transition-colors duration-500',
                  isTutor ? 'bg-emerald-100/60' : 'bg-blue-200/50'
                )}
                aria-hidden="true"
              />

              {isTutor ? (
                <div className="relative z-10 w-full flex items-center justify-center">
                  <img
                    src="/images/auth-tutor-classroom.png"
                    alt="Trở thành gia sư chuyên nghiệp cùng TutorHub"
                    className="pointer-events-none relative h-auto w-full select-none object-contain transition-all duration-300"
                    loading="eager"
                  />
                </div>
              ) : (
                <div className="relative z-10 w-full flex items-center justify-center">
                  <img
                    src="/images/auth-student-classroom.png"
                    alt="Hành trình học tập 1 kèm 1 cùng TutorHub"
                    className="pointer-events-none relative h-auto w-full select-none object-contain transition-all duration-300"
                    loading="eager"
                  />
                </div>
              )}
            </div>
          </section>

          {/* Right Column: Register Card */}
          <section className="flex justify-center lg:justify-end">
            <div className="w-full max-w-[480px] bg-white rounded-brand-xl p-5 sm:px-[34px] sm:py-[32px] border border-border shadow-brand-lg">
              {/* Card Header */}
              <div className="text-left">
                <h1 className="text-[24px] sm:text-[27px] font-bold text-fg tracking-tight leading-tight">
                  Tạo tài khoản TutorHub
                </h1>
                <p className="mt-1 text-[13px] sm:text-[13.5px] text-fg-secondary leading-relaxed">
                  Tham gia cộng đồng TutorHub ngay hôm nay.
                </p>
              </div>

              {/* Role Selector: 2 Cards with WAI-ARIA keyboard navigation */}
              <div className="mt-4 text-left">
                <div
                  className="grid grid-cols-2 gap-3"
                  role="radiogroup"
                  aria-label="Chọn loại tài khoản"
                >
                  {/* Option 1: Tôi là học viên */}
                  <button
                    type="button"
                    role="radio"
                    aria-checked={selectedRole === 'Student'}
                    tabIndex={selectedRole === 'Student' ? 0 : -1}
                    onClick={() => setSelectedRole('Student')}
                    onKeyDown={handleRoleKeyDown}
                    className={cn(
                      'p-2.5 sm:p-3 rounded-xl border text-left transition-all cursor-pointer flex items-center gap-2 sm:gap-2.5 outline-none focus-visible:ring-2 focus-visible:ring-brand-primary-600',
                      selectedRole === 'Student'
                        ? 'border-2 border-brand-primary-600 bg-brand-primary-50'
                        : 'border-border bg-white hover:border-neutral-300'
                    )}
                  >
                    <div className="w-7 h-7 sm:w-8 sm:h-8 rounded-lg flex items-center justify-center shrink-0">
                      <GraduationCap
                        className={cn(
                          'w-4 h-4 sm:w-5 sm:h-5 transition-colors',
                          selectedRole === 'Student' ? 'text-brand-primary-600' : 'text-neutral-500'
                        )}
                      />
                    </div>
                    <div className="min-w-0 flex-1 leading-snug">
                      <span
                        className={cn(
                          'font-bold text-[12px] sm:text-[13px] block whitespace-nowrap',
                          selectedRole === 'Student' ? 'text-brand-primary-600' : 'text-fg'
                        )}
                      >
                        Tôi là học viên
                      </span>
                      <span className="text-[10px] sm:text-[10.5px] text-neutral-500 block mt-0.5 truncate">
                        Tìm gia sư, mua khoá học
                      </span>
                    </div>
                  </button>

                  {/* Option 2: Tôi là gia sư */}
                  <button
                    type="button"
                    role="radio"
                    aria-checked={selectedRole === 'Tutor'}
                    tabIndex={selectedRole === 'Tutor' ? 0 : -1}
                    onClick={() => setSelectedRole('Tutor')}
                    onKeyDown={handleRoleKeyDown}
                    className={cn(
                      'p-2.5 sm:p-3 rounded-xl border text-left transition-all cursor-pointer flex items-center gap-2 sm:gap-2.5 outline-none focus-visible:ring-2 focus-visible:ring-brand-primary-600',
                      selectedRole === 'Tutor'
                        ? 'border-2 border-brand-primary-600 bg-brand-primary-50'
                        : 'border-border bg-white hover:border-neutral-300'
                    )}
                  >
                    <div className="w-7 h-7 sm:w-8 sm:h-8 rounded-lg flex items-center justify-center shrink-0">
                      <User
                        className={cn(
                          'w-4 h-4 sm:w-5 sm:h-5 transition-colors',
                          selectedRole === 'Tutor' ? 'text-brand-primary-600' : 'text-neutral-500'
                        )}
                      />
                    </div>
                    <div className="min-w-0 flex-1 leading-snug">
                      <span
                        className={cn(
                          'font-bold text-[12px] sm:text-[13px] block whitespace-nowrap',
                          selectedRole === 'Tutor' ? 'text-brand-primary-600' : 'text-fg'
                        )}
                      >
                        Tôi là gia sư
                      </span>
                      <span className="text-[10px] sm:text-[10.5px] text-neutral-500 block mt-0.5 truncate">
                        Mở lớp và tạo gói học
                      </span>
                    </div>
                  </button>
                </div>
              </div>

              {/* Registration Form */}
              <form noValidate onSubmit={handleSubmit} className="mt-3.5 text-left space-y-2.5">
                {/* 1. Họ và tên */}
                <div>
                  <label htmlFor="reg-fullname" className="block text-[13px] font-bold text-fg mb-1">
                    Họ và tên <span className="text-danger-strong" aria-hidden="true">*</span>
                  </label>
                  <div
                    className={cn(
                      'relative flex items-center h-11 sm:h-12 bg-white border rounded-brand-md px-3.5 transition-all',
                      fieldErrors.fullName
                        ? 'border-danger-strong ring-1 ring-danger/20 focus-within:border-danger-strong focus-within:ring-danger/20'
                        : 'border-control focus-within:border-brand-primary-600 focus-within:ring-2 focus-within:ring-brand-primary-600/20'
                    )}
                  >
                    <User className="w-4 h-4 text-fg-secondary shrink-0 mr-2.5 pointer-events-none" aria-hidden="true" />
                    <input
                      id="reg-fullname"
                      type="text"
                      required
                      autoComplete="name"
                      aria-label="Họ và tên"
                      aria-invalid={Boolean(fieldErrors.fullName)}
                      aria-describedby={fieldErrors.fullName ? 'fullname-error' : undefined}
                      value={fullName}
                      onChange={(e) => {
                        setFullName(e.target.value);
                        clearFieldError('fullName');
                      }}
                      placeholder="Nhập họ và tên của bạn"
                      className="w-full h-full text-base sm:text-[14px] text-fg placeholder:text-fg-secondary bg-transparent outline-none"
                    />
                  </div>
                  {fieldErrors.fullName && (
                    <p id="fullname-error" className="mt-1 text-[12px] text-danger-strong font-medium flex items-center gap-1" role="alert">
                      <AlertCircle className="w-3.5 h-3.5 shrink-0" aria-hidden="true" />
                      <span>{userFacingError(fieldErrors.fullName, 'Vui lòng kiểm tra thông tin ở mục này.')}</span>
                    </p>
                  )}
                </div>

                {/* 2. Email */}
                <div>
                  <label htmlFor="reg-email" className="block text-[13px] font-bold text-fg mb-1">
                    Email <span className="text-danger-strong" aria-hidden="true">*</span>
                  </label>
                  <div
                    className={cn(
                      'relative flex items-center h-11 sm:h-12 bg-white border rounded-brand-md px-3.5 transition-all',
                      fieldErrors.email
                        ? 'border-danger-strong ring-1 ring-danger/20 focus-within:border-danger-strong focus-within:ring-danger/20'
                        : 'border-control focus-within:border-brand-primary-600 focus-within:ring-2 focus-within:ring-brand-primary-600/20'
                    )}
                  >
                    <Mail className="w-4 h-4 text-fg-secondary shrink-0 mr-2.5 pointer-events-none" aria-hidden="true" />
                    <input
                      id="reg-email"
                      type="email"
                      required
                      autoComplete="email"
                      aria-label="Địa chỉ email"
                      aria-invalid={Boolean(fieldErrors.email)}
                      aria-describedby={fieldErrors.email ? 'email-error' : undefined}
                      value={email}
                      onChange={(e) => {
                        setEmail(e.target.value);
                        clearFieldError('email');
                      }}
                      placeholder="Nhập email của bạn"
                      className="w-full h-full text-base sm:text-[14px] text-fg placeholder:text-fg-secondary bg-transparent outline-none"
                    />
                  </div>
                  {fieldErrors.email && (
                    <p id="email-error" className="mt-1 text-[12px] text-danger-strong font-medium flex items-center gap-1" role="alert">
                      <AlertCircle className="w-3.5 h-3.5 shrink-0" aria-hidden="true" />
                      <span>{userFacingError(fieldErrors.email, 'Vui lòng kiểm tra thông tin ở mục này.')}</span>
                    </p>
                  )}
                </div>

                {/* 3. Số điện thoại */}
                <div>
                  <label htmlFor="reg-phone" className="block text-[13px] font-bold text-fg mb-1">
                    Số điện thoại
                  </label>
                  <div
                    className={cn(
                      'relative flex items-center h-11 sm:h-12 bg-white border rounded-brand-md px-3.5 transition-all',
                      fieldErrors.phoneNumber
                        ? 'border-danger-strong ring-1 ring-danger/20 focus-within:border-danger-strong focus-within:ring-danger/20'
                        : 'border-control focus-within:border-brand-primary-600 focus-within:ring-2 focus-within:ring-brand-primary-600/20'
                    )}
                  >
                    <Phone className="w-4 h-4 text-fg-secondary shrink-0 mr-2.5 pointer-events-none" aria-hidden="true" />
                    <input
                      id="reg-phone"
                      type="tel"
                      autoComplete="tel"
                      aria-label="Số điện thoại"
                      aria-invalid={Boolean(fieldErrors.phoneNumber)}
                      aria-describedby={fieldErrors.phoneNumber ? 'phone-error' : undefined}
                      value={phoneNumber}
                      onChange={(e) => {
                        setPhoneNumber(e.target.value);
                        clearFieldError('phoneNumber');
                      }}
                      placeholder="VD: 0912345678"
                      className="w-full h-full text-base sm:text-[14px] text-fg placeholder:text-fg-secondary bg-transparent outline-none"
                    />
                  </div>
                  {fieldErrors.phoneNumber && (
                    <p id="phone-error" className="mt-1 text-[12px] text-danger-strong font-medium flex items-center gap-1" role="alert">
                      <AlertCircle className="w-3.5 h-3.5 shrink-0" aria-hidden="true" />
                      <span>{userFacingError(fieldErrors.phoneNumber, 'Vui lòng kiểm tra thông tin ở mục này.')}</span>
                    </p>
                  )}
                </div>

                {/* 4. Mật khẩu */}
                <div>
                  <label htmlFor="reg-password" className="block text-[13px] font-bold text-fg mb-1">
                    Mật khẩu <span className="text-danger-strong" aria-hidden="true">*</span>
                  </label>
                  <div
                    className={cn(
                      'relative flex items-center h-11 sm:h-12 bg-white border rounded-brand-md px-3.5 transition-all',
                      fieldErrors.password
                        ? 'border-danger-strong ring-1 ring-danger/20 focus-within:border-danger-strong focus-within:ring-danger/20'
                        : 'border-control focus-within:border-brand-primary-600 focus-within:ring-2 focus-within:ring-brand-primary-600/20'
                    )}
                  >
                    <Lock className="w-4 h-4 text-fg-secondary shrink-0 mr-2.5 pointer-events-none" aria-hidden="true" />
                    <input
                      id="reg-password"
                      type={showPassword ? 'text' : 'password'}
                      required
                      autoComplete="new-password"
                      aria-label="Mật khẩu"
                      aria-invalid={Boolean(fieldErrors.password)}
                      aria-describedby={fieldErrors.password ? 'password-error' : undefined}
                      value={password}
                      onChange={(e) => {
                        setPassword(e.target.value);
                        clearFieldError('password');
                      }}
                      placeholder="Tạo mật khẩu"
                      className="w-full h-full pr-8 text-base sm:text-[14px] text-fg placeholder:text-fg-secondary bg-transparent outline-none"
                    />
                    <button
                      type="button"
                      onClick={() => setShowPassword(!showPassword)}
                      className="absolute right-2 inline-flex h-10 w-10 items-center justify-center rounded-brand-sm text-fg-secondary hover:text-fg transition-colors cursor-pointer"
                      aria-label={showPassword ? 'Ẩn mật khẩu' : 'Hiện mật khẩu'}
                    >
                      {showPassword ? <Eye className="w-4 h-4" /> : <EyeOff className="w-4 h-4" />}
                    </button>
                  </div>
                  {fieldErrors.password && (
                    <p id="password-error" className="mt-1 text-[12px] text-danger-strong font-medium flex items-center gap-1" role="alert">
                      <AlertCircle className="w-3.5 h-3.5 shrink-0" aria-hidden="true" />
                      <span>{userFacingError(fieldErrors.password, 'Vui lòng kiểm tra thông tin ở mục này.')}</span>
                    </p>
                  )}
                </div>

                {/* 5. Checkbox Điều khoản: mặc định false, tự xuống dòng tự nhiên không bị cắt cụt */}
                <div className="pt-1">
                  <label className="flex items-start gap-2.5 cursor-pointer select-none text-[12.5px] text-fg-secondary">
                    <input
                      type="checkbox"
                      checked={agreeTerms}
                      aria-label="Đồng ý với điều khoản sử dụng và chính sách bảo mật"
                      aria-invalid={Boolean(fieldErrors.agreeTerms)}
                      aria-describedby={fieldErrors.agreeTerms ? 'terms-error' : undefined}
                      onChange={(e) => {
                        setAgreeTerms(e.target.checked);
                        clearFieldError('agreeTerms');
                      }}
                      className="w-4 h-4 mt-0.5 rounded text-brand-primary-600 focus:ring-brand-primary-600 border-control cursor-pointer shrink-0"
                    />
                    <span className="leading-relaxed">
                      Tôi đồng ý với{' '}
                      <Link to="/terms" className="text-brand-primary-700 font-medium hover:underline">
                        Điều khoản sử dụng
                      </Link>{' '}
                      và{' '}
                      <Link to="/privacy" className="text-brand-primary-700 font-medium hover:underline">
                        Chính sách bảo mật
                      </Link>{' '}
                      của TutorHub.
                    </span>
                  </label>
                  {fieldErrors.agreeTerms && (
                    <p id="terms-error" className="mt-1.5 text-[12px] text-danger-strong font-medium flex items-center gap-1 pl-6" role="alert">
                      <AlertCircle className="w-3.5 h-3.5 shrink-0" aria-hidden="true" />
                      <span>{userFacingError(fieldErrors.agreeTerms, 'Vui lòng kiểm tra thông tin ở mục này.')}</span>
                    </p>
                  )}
                </div>

                {/* 6. Primary CTA Button */}
                {submitError && <p role="alert" className="rounded-xl border border-danger/30 bg-danger-subtle p-3 text-sm text-danger-strong">{submitError}</p>}
                <div className="pt-1.5">
                  <Button
                    type="submit"
                    variant="primary"
                    size="lg"
                    fullWidth
                    loading={loading}
                    iconRight={!loading && <ArrowRight className="w-4 h-4" aria-hidden="true" />}
                    className="h-12 text-[15px]"
                  >
                    {loading ? 'Đang tạo tài khoản…' : 'Tạo tài khoản'}
                  </Button>
                </div>
              </form>

              {/* 7. Social Registration (Google OIDC redirect, preserves selected role & requires terms) */}
              <GoogleSignInSection
                mode="register"
                role={selectedRole}
                returnUrl={authLinkState.returnUrl}
                disabled={loading || !agreeTerms}
                disabledHint={!agreeTerms ? 'Tích chọn đồng ý điều khoản ở trên để đăng ký bằng Google.' : ''}
                onDisabledClick={() => {
                  if (!agreeTerms) {
                    setFieldErrors((prev) => ({
                      ...prev,
                      agreeTerms: 'Bạn cần đồng ý với điều khoản để tiếp tục.',
                    }));
                  }
                }}
                onError={setSubmitError}
              />


              {/* Bottom Login Link */}
              <p className="text-[13px] text-fg-secondary text-center mt-3.5">
                Đã có tài khoản?{' '}
                <Link to="/auth/login" state={authLinkState} className="text-brand-primary-600 font-bold hover:underline ml-1">
                  Đăng nhập ngay
                </Link>
              </p>
            </div>
          </section>
        </div>
      </main>
    </div>
  );
}
