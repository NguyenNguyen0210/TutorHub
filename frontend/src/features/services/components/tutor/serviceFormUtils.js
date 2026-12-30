import { validateServiceDemoVideo } from '../../utils/serviceDemoVideo.js';

export const SHORT_DESCRIPTION_MAX = 200;
export const DESCRIPTION_MAX = 2000;
export const TAGS_MAX = 10;
export const AUDIENCE_MAX = 8;
export const FAQ_MAX = 10;

export const EMPTY_SESSION = { title: '', description: '', keyTopicsText: '', durationMinutes: '' };
export const EMPTY_FAQ = { question: '', answer: '' };

/**
 * Parse a comma-separated tags string into a trimmed, deduped array
 * (case-insensitive dedupe, first occurrence wins).
 */
export function parseTags(raw) {
  if (!raw) return [];
  const seen = new Set();
  const out = [];
  String(raw)
    .split(',')
    .forEach((part) => {
      const tag = part.trim();
      if (!tag) return;
      const key = tag.toLowerCase();
      if (seen.has(key)) return;
      seen.add(key);
      out.push(tag);
    });
  return out;
}

/** Split a textarea value into trimmed non-empty lines. */
export function splitLines(raw) {
  return String(raw || '')
    .split('\n')
    .map((line) => line.trim())
    .filter(Boolean);
}

export function createInitialFormState(subjectId = '') {
  return {
    subjectId,
    title: '',
    shortDescription: '',
    description: '',
    learningScope: '',
    expectedOutcome: '',
    totalSessions: 10,
    sessionDurationMinutes: 60,
    price: 2000000,
    trialVideoUrl: '',
    trialVideoFile: null,
    tags: '',
    coverImageUrl: '',
    coverImageFile: null,
    // Section 4 — editor-local shapes (converted to backend payload on submit).
    sessions: [],
    targetAudienceText: '',
    prerequisitesText: '',
    faqs: [],
  };
}

/**
 * Per-step validation for the service creation wizard (T05).
 * Returns `{ step, fieldId, message }` for the first error or `null` when valid.
 * Preserves the exact existing step-gate conditions.
 */
export function validateWizardStep(step, formData) {
  const title = (formData.title || '').trim();
  const description = (formData.description || '').trim();
  const shortDescription = (formData.shortDescription || '').trim();
  const tags = parseTags(formData.tags);
  const audience = splitLines(formData.targetAudienceText);
  const prereqs = splitLines(formData.prerequisitesText);
  const faqRows = Array.isArray(formData.faqs) ? formData.faqs : [];

  switch (step) {
    case 1:
      if (!formData.subjectId) {
        return { step: 1, fieldId: 'service-subject', message: 'Vui lòng chọn môn học cho gói dịch vụ.' };
      }
      if (!title || title.length < 5) {
        return { step: 1, fieldId: 'service-title', message: 'Tên gói học cần ít nhất 5 ký tự.' };
      }
      if (!description || description.length < 20) {
        return { step: 1, fieldId: 'service-desc', message: 'Mô tả chi tiết cần ít nhất 20 ký tự.' };
      }
      if (shortDescription.length > SHORT_DESCRIPTION_MAX) {
        return { step: 1, fieldId: 'service-short', message: `Mô tả ngắn tối đa ${SHORT_DESCRIPTION_MAX} ký tự.` };
      }
      if (tags.length > TAGS_MAX) {
        return { step: 1, fieldId: 'service-tags', message: `Tối đa ${TAGS_MAX} thẻ liên quan cho mỗi gói học.` };
      }
      return null;
    case 2:
      if (audience.length > AUDIENCE_MAX) {
        return { step: 2, fieldId: 'service-audience', message: `Đối tượng phù hợp tối đa ${AUDIENCE_MAX} mục (mỗi mục một dòng).` };
      }
      if (prereqs.length > AUDIENCE_MAX) {
        return { step: 2, fieldId: 'service-prereq', message: `Điều kiện tiên quyết tối đa ${AUDIENCE_MAX} mục (mỗi mục một dòng).` };
      }
      if (faqRows.length > FAQ_MAX) {
        return { step: 2, fieldId: 'service-faq-label', message: `Câu hỏi thường gặp tối đa ${FAQ_MAX} mục.` };
      }
      return null;
    case 3:
      if (Number(formData.totalSessions) < 1) {
        return { step: 3, fieldId: 'service-sessions', message: 'Số buổi học phải từ 1 buổi trở lên.' };
      }
      if (Number(formData.price) <= 0) {
        return { step: 3, fieldId: 'service-price', message: 'Giá gói học phải lớn hơn 0 ₫.' };
      }
      return null;
    default:
      return null;
  }
}

/**
 * Full form validation for T05 Step 5 ("Xem trước & đăng").
 * Keeps the exact rules of `validateServiceForm(formData, 'create')` + `collectFaqs(formData)`
 * while pointing to `{ step, fieldId, message }` so the user can jump directly to fix it.
 */
export function validateWizardForm(formData) {
  const step1 = validateWizardStep(1, formData);
  if (step1) return step1;

  const step3 = validateWizardStep(3, formData);
  if (step3) return step3;

  const videoError = validateServiceDemoVideo(formData.trialVideoFile);
  if (videoError) {
    return { step: 4, fieldId: 'service-demo-video', message: videoError };
  }

  const totalSessionsNum = Number(formData.totalSessions) || 0;
  const sessions = Array.isArray(formData.sessions) ? formData.sessions : [];
  if (sessions.length > totalSessionsNum) {
    return {
      step: 2,
      fieldId: 'service-sessions-heading',
      message: `Số buổi chi tiết (${sessions.length}) vượt quá tổng số buổi của gói (${totalSessionsNum}).`,
    };
  }
  for (let i = 0; i < sessions.length; i += 1) {
    if (!(sessions[i]?.title || '').trim()) {
      return {
        step: 2,
        fieldId: `service-session-${i}-title`,
        message: `Buổi ${i + 1} chưa có tiêu đề. Vui lòng nhập tiêu đề cho từng buổi.`,
      };
    }
  }

  const step2 = validateWizardStep(2, formData);
  if (step2) return step2;

  const faqRows = Array.isArray(formData.faqs) ? formData.faqs : [];
  for (let i = 0; i < faqRows.length; i += 1) {
    const question = (faqRows[i]?.question || '').trim();
    const answer = (faqRows[i]?.answer || '').trim();
    if (!question && !answer) continue;
    if (!question) {
      return {
        step: 2,
        fieldId: `service-faq-${i}-q`,
        message: `Mục hỏi đáp số ${i + 1} cần cả câu hỏi và câu trả lời.`,
      };
    }
    if (!answer) {
      return {
        step: 2,
        fieldId: `service-faq-${i}-a`,
        message: `Mục hỏi đáp số ${i + 1} cần cả câu hỏi và câu trả lời.`,
      };
    }
  }

  return null;
}

/**
 * Validate the service form. Returns an error message (vi) or null when valid.
 * `mode: 'create'` additionally requires a subject.
 */
export function validateServiceForm(formData, mode = 'update') {
  if (!formData.title.trim() || formData.title.trim().length < 5) {
    return 'Tiêu đề gói học cần tối thiểu 5 ký tự.';
  }

  if (!formData.description.trim() || formData.description.trim().length < 20) {
    return 'Mô tả gói học cần tối thiểu 20 ký tự để học viên nắm rõ lộ trình.';
  }

  const shortDescription = (formData.shortDescription || '').trim();
  if (shortDescription.length > SHORT_DESCRIPTION_MAX) {
    return `Mô tả ngắn tối đa ${SHORT_DESCRIPTION_MAX} ký tự.`;
  }

  const tags = parseTags(formData.tags);
  if (tags.length > TAGS_MAX) {
    return `Tối đa ${TAGS_MAX} thẻ liên quan cho mỗi gói học.`;
  }

  if (Number(formData.totalSessions) < 1) {
    return 'Số buổi học phải từ 1 buổi trở lên.';
  }

  if (Number(formData.price) <= 0) {
    return 'Học phí gói học phải lớn hơn 0 ₫.';
  }

  const videoError = validateServiceDemoVideo(formData.trialVideoFile);
  if (videoError) {
    return videoError;
  }

  const totalSessionsNum = Number(formData.totalSessions) || 0;
  const sessions = Array.isArray(formData.sessions) ? formData.sessions : [];
  if (sessions.length > totalSessionsNum) {
    return `Số buổi chi tiết (${sessions.length}) vượt quá tổng số buổi của gói (${totalSessionsNum}).`;
  }
  for (let i = 0; i < sessions.length; i += 1) {
    if (!(sessions[i]?.title || '').trim()) {
      return `Buổi ${i + 1} chưa có tiêu đề. Vui lòng nhập tiêu đề cho từng buổi.`;
    }
  }

  const targetAudience = splitLines(formData.targetAudienceText);
  if (targetAudience.length > AUDIENCE_MAX) {
    return `Đối tượng phù hợp tối đa ${AUDIENCE_MAX} mục (mỗi mục một dòng).`;
  }

  const prerequisites = splitLines(formData.prerequisitesText);
  if (prerequisites.length > AUDIENCE_MAX) {
    return `Điều kiện tiên quyết tối đa ${AUDIENCE_MAX} mục (mỗi mục một dòng).`;
  }

  const faqRows = Array.isArray(formData.faqs) ? formData.faqs : [];
  if (faqRows.length > FAQ_MAX) {
    return `Câu hỏi thường gặp tối đa ${FAQ_MAX} mục.`;
  }

  if (mode === 'create' && !formData.subjectId) {
    return 'Vui lòng chọn môn học cho gói dịch vụ.';
  }

  return null;
}

/**
 * Collect FAQ rows into backend shape. Returns { faqs } or { error }.
 * Split out because empty rows are skipped silently while half-filled rows
 * are a validation error.
 */
export function collectFaqs(formData) {
  const faqRows = Array.isArray(formData.faqs) ? formData.faqs : [];
  const faqs = [];
  for (let i = 0; i < faqRows.length; i += 1) {
    const question = (faqRows[i]?.question || '').trim();
    const answer = (faqRows[i]?.answer || '').trim();
    if (!question && !answer) continue;
    if (!question || !answer) {
      return { error: `Mục hỏi đáp số ${i + 1} cần cả câu hỏi và câu trả lời.` };
    }
    faqs.push({ question, answer });
  }
  return { faqs };
}

/**
 * Convert editor-local shapes back to the backend payload shape.
 * sessionIndex is auto-assigned by position (1-based).
 * `mode: 'create'` includes subjectId + commercial terms.
 * `mode: 'update'` includes commercial terms only when not locked (non-Published).
 */
export function buildServicePayload(formData, { mode = 'create', lockCommercialTerms = false } = {}) {
  const sessions = Array.isArray(formData.sessions) ? formData.sessions : [];
  const curriculum = sessions.map((s, i) => {
    const item = { sessionIndex: i + 1, title: (s.title || '').trim() };
    const desc = (s.description || '').trim();
    if (desc) item.description = desc;
    const topics = parseTags(s.keyTopicsText);
    if (topics.length) item.keyTopics = topics;
    const dur = Number(s.durationMinutes);
    if (dur > 0) item.durationMinutes = dur;
    return item;
  });

  const targetAudience = splitLines(formData.targetAudienceText);
  const prerequisites = splitLines(formData.prerequisitesText);
  const { faqs } = collectFaqs(formData);

  const shortDescription = (formData.shortDescription || '').trim();
  const tags = parseTags(formData.tags);
  const coverImageUrl = (formData.coverImageUrl || '').trim();
  const trialVideoUrl = (formData.trialVideoUrl || '').trim();
  const updating = mode === 'update';

  const payload = {
    title: formData.title.trim(),
    description: formData.description.trim(),
    learningScope: formData.learningScope.trim() || (updating ? '' : null),
    expectedOutcome: formData.expectedOutcome.trim() || (updating ? '' : null),
    trialVideoUrl: trialVideoUrl || (updating ? '' : null),
    ...(!lockCommercialTerms && (updating || shortDescription) ? { shortDescription } : {}),
    ...(!lockCommercialTerms && (updating || tags.length) ? { tags } : {}),
    ...(!lockCommercialTerms && (updating || coverImageUrl) ? { coverImageUrl } : {}),
    ...(updating || curriculum.length ? { curriculum } : {}),
    ...(updating || targetAudience.length ? { targetAudience } : {}),
    ...(updating || prerequisites.length ? { prerequisites } : {}),
    ...(updating || faqs.length ? { faqs } : {}),
  };

  // PATCH uses null/omission for "no change"; explicit empty values clear fields.
  if (mode === 'create' || !lockCommercialTerms) {
    payload.totalSessions = Number(formData.totalSessions);
    payload.sessionDurationMinutes = Number(formData.sessionDurationMinutes);
    payload.price = Number(formData.price);
  }
  if (mode === 'create') {
    payload.subjectId = formData.subjectId;
  }

  return payload;
}
