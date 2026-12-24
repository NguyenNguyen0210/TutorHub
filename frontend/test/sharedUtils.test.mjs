import test, { describe } from 'node:test';
import assert from 'node:assert/strict';
import { formatCurrency, formatVndNumber } from '../src/shared/utils/money.js';
import { suggestSubjects, highlightParts } from '../src/features/discovery/utils/searchText.js';
import { readdirSync, readFileSync } from 'node:fs';
import { join } from 'node:path';
import { fileURLToPath, URL } from 'node:url';
import icons, { resolveIconName } from '../src/shared/lib/iconMap.js';
import registry, { getLucideIcon } from '../src/shared/lib/lucideRegistry.js';
import { profilePayload, profileValues, validateProfile, validateAvatar, squareCrop, AVATAR_MAX_BYTES } from '../src/features/profile/utils/profileSettings.js';
import { getErrorPresentation } from '../src/shared/utils/errorPresentation.js';
import { userFacingError } from '../src/shared/utils/userFacingError.js';
import { ACCOUNT_STATUS, SESSION_STATUS, getSessionStatusMeta } from '../src/shared/config/enums.js';
import { getPaymentReturnMessage } from '../src/features/checkout/utils/paymentReturn.js';

describe('moneyFormatting', () => {
  test('VND amounts preserve up to two decimal places without padding', () => {
    for (const [value, expected] of [
      [0, '0'], [0.01, '0,01'], [100000, '100.000'], [100000.5, '100.000,5'],
      ['49999.99', '49.999,99'], [-100000.01, '-100.000,01'], [9999999999.99, '9.999.999.999,99'],
    ]) {
      assert.equal(formatVndNumber(value), expected);
      assert.equal(formatCurrency(value).replace(/\s/g, ' '), expected + ' ₫');
    }
    assert.equal(formatVndNumber(123456.78, 0), '123.457');
    for (const value of [NaN, null, undefined, Infinity]) assert.equal(formatVndNumber(value), '0');
  });
});

describe('searchText', () => {
  test('subject suggestions prefer prefixes, ignore accents and cap at six', () => {
    const names = ['Kế toán', 'Toán', 'Toán lớp 12', 'Toán 1', 'Toán 2', 'Toán 3', 'Toán 4'];
    const subjects = names.map(name => ({ name }));
    assert.deepEqual(suggestSubjects(subjects, ' TOAN '), names.slice(1));
    assert.deepEqual(suggestSubjects(subjects, ' '), []);
  });

  test('highlights preserve original text and punctuation', () => {
    assert.deepEqual(highlightParts('Nguyễn Văn An', 'nguyen an'), ['', 'Nguyễn', ' V', 'ăn', ' ', 'An', '']);
    assert.deepEqual(highlightParts('Đo\u0302\u0303 C++', 'do C++'), ['', 'Đo\u0302\u0303', ' ', 'C++', '']);
    assert.deepEqual(highlightParts('C# .NET 100%', '.net %'), ['C# ', '.NET', ' 100', '%', '']);
  });
});

describe('iconMap', () => {
  test('literal Icon names resolve through the mapping and the registered Lucide components', () => {
    const root = fileURLToPath(new URL('../src/', import.meta.url));
    for (const file of readdirSync(root, { recursive: true }).filter(name => name.endsWith('.jsx'))) {
      const source = readFileSync(join(root, file), 'utf8');
      for (const [, name] of source.matchAll(/<Icon\b[^<>]*?\sname=["']([^"']+)["']/g)) {
        assert.ok(Object.hasOwn(icons, name), file + ' missing mapping for ' + name);
        const mapped = resolveIconName(name);
        assert.ok(registry[mapped], file + ' missing Lucide icon ' + mapped);
        assert.equal(getLucideIcon(mapped), registry[mapped]);
      }
    }
  });
});

describe('calloutVariants', () => {
  test('literal Callout variants use the supported semantic tones', () => {
    const variants = ['info', 'success', 'warning', 'danger', 'neutral'];
    const root = fileURLToPath(new URL('../src/', import.meta.url));
    for (const file of readdirSync(root, { recursive: true }).filter(name => name.endsWith('.jsx'))) {
      const source = readFileSync(join(root, file), 'utf8');
      for (const [, tone] of source.matchAll(/<Callout\b[^<>]*?\svariant=["']([^"']+)["']/g)) {
        assert.ok(variants.includes(tone), file + ' unexpected Callout variant ' + tone);
      }
    }
  });
});

describe('profileSettings', () => {
  test('clearing optional profile fields sends null and leaves login email out of update', () => {
    assert.deepEqual(profilePayload(profileValues({ fullName: '  Thảo Vy  ', email: 'student@test.local', phone: '', avatarUrl: '' })), { fullName: 'Thảo Vy', phone: null, avatarUrl: null });
  });

  test('profile validation matches Vietnamese mobile formats and rejects unsafe avatar URLs', () => {
    for (const phone of ['0912345678', '+84 912 345 678', '84912345678', '']) {
      assert.deepEqual(validateProfile(profileValues({ fullName: 'Thảo Vy', phone })), {});
    }
    const errors = validateProfile(profileValues({ fullName: 'V', phone: '123', avatarUrl: 'javascript:alert(1)' }));
    assert.deepEqual(Object.keys(errors), ['fullName', 'phone', 'avatarUrl']);
  });

  test('tutor PATCH explicitly clears optional fields instead of omitting them with null', () => {
    assert.deepEqual(profilePayload(profileValues({ fullName: 'Gia sư' }), true), { fullName: 'Gia sư', phone: '', avatarUrl: '', bio: '', education: '', experienceYears: 0 });
  });

  test('avatar rejects documents, empty files and oversized images before upload', () => {
    assert.ok(validateAvatar({ type: 'application/pdf', size: 100 }));
    assert.ok(validateAvatar({ type: 'image/png', size: 0 }));
    assert.ok(validateAvatar({ type: 'image/png', size: AVATAR_MAX_BYTES + 1 }));
    for (const type of ['image/jpeg', 'image/png', 'image/webp']) assert.equal(validateAvatar({ type, size: AVATAR_MAX_BYTES }), '');
  });

  test('square crop stays within landscape and portrait images while zooming and panning', () => {
    for (const [width, height] of [[1200, 800], [800, 1200]]) for (const zoom of [1, 2, 3]) for (const position of [0, 50, 100]) {
      const crop = squareCrop(width, height, zoom, position, position);
      assert.ok(crop.side > 0 && crop.x >= 0 && crop.y >= 0);
      assert.ok(crop.x + crop.side <= width && crop.y + crop.side <= height);
    }
  });
});

describe('errorPresentation', () => {
  test('an unknown client error does not falsely report a network outage', () => {
    assert.equal(getErrorPresentation(new Error('render problem')).kind, 'unknown');
    assert.equal(getErrorPresentation(undefined).kind, 'unknown');
    assert.equal(getErrorPresentation({ status: 0 }).kind, 'network');
  });

  test('HTTP status controls recovery even when the error kind is missing or stale', () => {
    assert.equal(getErrorPresentation({ status: 404, kind: 'network' }).kind, 'notFound');
    assert.equal(getErrorPresentation({ response: { status: 503 } }).kind, 'server');
    assert.equal(getErrorPresentation({ status: 429 }).kind, 'throttled');
  });

  test('retry is available for recoverable failures, not missing content or restricted access', () => {
    for (const status of [0, 409, 429, 500, 503]) assert.equal(getErrorPresentation({ status }).canRetry, true);
    for (const status of [401, 403, 404]) assert.equal(getErrorPresentation({ status }).canRetry, false);
  });

  test('presentation preserves the original error and never interpolates diagnostics', () => {
    const error = Object.freeze({ status: 500, kind: 'server', message: 'Exception at endpoint /secret', traceId: 'original-trace' });
    const state = getErrorPresentation(error);
    assert.equal(error.message, 'Exception at endpoint /secret');
    assert.equal(error.traceId, 'original-trace');
    assert.doesNotMatch(JSON.stringify(state), /Exception|endpoint|secret|original-trace/);
  });

  test('unrecognized kind names use a safe presentation', () => {
    assert.equal(getErrorPresentation({ kind: 'constructor' }).kind, 'unknown');
  });
});

describe('userFacingError', () => {
  test('known account and financial errors retain actionable, accurate reasons', () => {
    assert.match(userFacingError({ message: 'Invalid email or password.' }), /Email hoặc mật khẩu chưa đúng/);
    assert.match(userFacingError({ message: 'Current password is incorrect.' }), /Mật khẩu hiện tại/);
    assert.match(userFacingError({ message: 'Withdrawal amount must be at least 50,000 VND.' }), /50\.000/);
    assert.match(userFacingError({ message: 'Top-up amount must be at least 10,000 VND.' }), /10\.000/);
    assert.equal(userFacingError({ message: 'Số dư đã thay đổi. Vui lòng kiểm tra lại ví.' }), 'Số dư đã thay đổi. Vui lòng kiểm tra lại ví.');
  });
  test('presentation hides diagnostics without changing the error used by business logic', () => {
    const error = Object.freeze({ message: 'Request failed with status code 500', status: 500, errors: Object.freeze(['System.InvalidOperationException at Microsoft.EntityFrameworkCore']) });
    const fallback = 'Chưa lưu được gói học. Vui lòng thử lại.';
    assert.equal(userFacingError(error, fallback), fallback);
    assert.equal(error.message, 'Request failed with status code 500');
    assert.equal(error.status, 500);
    assert.equal(userFacingError('Dữ liệu payload không hợp lệ', fallback), fallback);
    assert.equal(userFacingError('Cannot update record', fallback), fallback);
    assert.equal(userFacingError('constructor', fallback), fallback);
    for (const term of ['Entity', 'DTO', 'Payload', 'Endpoint', 'Null', 'Undefined', 'Enum', 'Boolean', 'Fetch', 'Execute', 'Trigger', 'Process'])
      assert.equal(userFacingError(`Lỗi ${term} khi xử lý`, fallback), fallback);
    assert.equal(userFacingError('ID của đơn hàng chưa hợp lệ.'), 'Mã của đơn hàng chưa hợp lệ.');
  });
  test('validation details are translated when the envelope only contains a generic error', () => {
    assert.equal(userFacingError({ message: 'Validation failed', errors: ['Email is required.'] }), 'Vui lòng nhập email.');
    assert.equal(userFacingError({ message: 'Lỗi xử lý nghiệp vụ', errors: ['Số dư ví không đủ để rút tiền.'] }), 'Số dư ví không đủ để rút tiền.');
    assert.equal(userFacingError({ response: { status: 400, data: { message: 'Validation failed', errors: ['Full name is required.'] } } }), 'Vui lòng nhập họ và tên.');
    assert.match(userFacingError({ status: 429 }), /chờ một chút/);
    assert.equal(userFacingError('Mã OTP phải có đúng 6 chữ số.'), 'Mã xác nhận phải có đúng 6 chữ số.');
  });
  test('an unknown status has a neutral label while API enum values remain unchanged', () => {
    assert.deepEqual(getSessionStatusMeta('UnknownBackendStatus'), { label: 'Chưa rõ trạng thái', color: 'neutral' });
    assert.equal(SESSION_STATUS.AWAITING_PAYOUT, 'AwaitingPayout');
    assert.equal(ACCOUNT_STATUS.BANNED, 'Banned');
  });
  test('payment copy keeps the verified result while hiding diagnostic content', () => {
    const result = Object.freeze({ success: true, status: 'Completed', message: 'Lỗi payload tại callback', amount: 100000 });
    assert.match(getPaymentReturnMessage(result, false), /lịch sử giao dịch/);
    assert.equal(result.success, true);
    assert.equal(result.status, 'Completed');
    assert.match(getPaymentReturnMessage({ message: 'Payment completed successfully and is being confirmed.' }, false), /Thanh toán đã hoàn tất/);
  });
});
