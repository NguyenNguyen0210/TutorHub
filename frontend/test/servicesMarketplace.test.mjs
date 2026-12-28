import test, { describe } from 'node:test';
import assert from 'node:assert/strict';
import { trialLessonMedia, validImageLink } from '../src/features/services/utils/trialLessonMedia.js';
import { validateServiceEditor } from '../src/features/services/utils/serviceEditor.js';
import { serviceToForm, serviceListingReturn } from '../src/features/services/utils/tutorServiceManagement.js';
import { DEMO_VIDEO_MAX_BYTES, formatVideoSize, validateServiceDemoVideo } from '../src/features/services/utils/serviceDemoVideo.js';
import { buildServicePayload, createInitialFormState, validateWizardStep, validateWizardForm } from '../src/features/services/components/tutor/serviceFormUtils.js';
import { reviewSummary } from '../src/features/tutors/utils/reviewSummary.js';
import { formatRating, getPaginationRange, formatCount } from '../src/features/discovery/utils/marketplaceHelpers.js';

describe('serviceEditor', () => {
  const service = { title: 'A complete package', description: 'A complete course description for students.', totalSessions: 15, sessionDurationMinutes: 90, price: 3450000, status: 'Published', trialLessonUrl: 'https://meet.google.com/abc-defg-hij' };

  test('trial media recognizes real providers without embedding meeting links or lookalike hosts', () => {
    assert.equal(trialLessonMedia('https://youtu.be/abcdefghijk?t=10').embed, 'https://www.youtube-nocookie.com/embed/abcdefghijk');
    assert.equal(trialLessonMedia('https://vimeo.com/12345').embed, 'https://player.vimeo.com/video/12345');
    assert.equal(trialLessonMedia('https://example.com/video.mp4?token=ok').direct, true);
    assert.equal(trialLessonMedia(service.trialLessonUrl).kind, 'meeting');
    assert.equal(trialLessonMedia('https://youtube.com.evil.example/watch?v=abcdefghijk').kind, 'link');
    assert.equal(trialLessonMedia('javascript:alert(1)'), null);
    assert.equal(validImageLink('data:image/png;base64,abc'), false);
  });

  test('legacy trial links stay read-only while the uploaded demo video is validated instead', () => {
    const form = serviceToForm(service);
    assert.equal(validateServiceEditor(form, service), null);
    // The old external link is no longer editable, so changing it cannot block a save.
    assert.equal(validateServiceEditor({ ...form, trialLessonUrl: 'https://meet.google.com/new-link' }, service), null);

    const videoError = (file) => validateServiceEditor({ ...form, trialVideoFile: file }, service);
    assert.equal(videoError({ name: 'clip.mov', type: 'video/quicktime', size: 1024 }).fieldId, 'service-demo-video');
    assert.equal(videoError({ name: 'clip.mp4', type: 'video/mp4', size: 101 * 1024 * 1024 }).fieldId, 'service-demo-video');
    assert.equal(videoError({ name: 'clip.mp4', type: 'video/mp4', size: 12 * 1024 * 1024 }), null);
  });

  test('validation targets collapsed lesson and FAQ fields and enforces actual curriculum constraints', () => {
    const form = serviceToForm(service);
    form.sessions = Array.from({ length: 8 }, (_, index) => ({ title: `Lesson ${index + 1}`, description: '', durationMinutes: '', keyTopicsText: '' }));
    form.sessions[7].title = '';
    assert.equal(validateServiceEditor(form, service).fieldId, 'service-session-7-title');
    form.sessions[7].title = 'Lesson eight';
    form.sessions[7].durationMinutes = 15;
    assert.equal(validateServiceEditor(form, service).fieldId, 'service-session-7-duration');
    form.sessions[7].durationMinutes = 90;
    form.faqs = [{ question: 'Question', answer: '' }];
    assert.equal(validateServiceEditor(form, service).fieldId, 'service-faq-0-a');
  });
});

describe('serviceDemoVideo', () => {
  test('demo video accepts only MP4 files within 100 MB', () => {
    assert.equal(validateServiceDemoVideo(null), null);
    assert.equal(validateServiceDemoVideo({ name: 'demo.mp4', type: 'video/mp4', size: 12 * 1024 * 1024 }), null);
    // Browsers sometimes omit the MIME type for .mp4 files.
    assert.equal(validateServiceDemoVideo({ name: 'DEMO.MP4', type: '', size: 1024 }), null);

    assert.match(validateServiceDemoVideo({ name: 'demo.mov', type: 'video/quicktime', size: 1024 }), /MP4/);
    assert.match(validateServiceDemoVideo({ name: 'demo.mp4', type: 'video/webm', size: 1024 }), /MP4/);
    assert.match(validateServiceDemoVideo({ name: 'demo.mp4', type: 'video/mp4', size: 0 }), /rỗng/);
    assert.match(
      validateServiceDemoVideo({ name: 'demo.mp4', type: 'video/mp4', size: DEMO_VIDEO_MAX_BYTES + 1 }),
      /tối đa 100 MB/,
    );
  });

  test('file sizes are formatted for the picker hint', () => {
    assert.equal(formatVideoSize(900 * 1024), '900 KB');
    assert.equal(formatVideoSize(5 * 1024 * 1024), '5.0 MB');
    assert.equal(formatVideoSize(24 * 1024 * 1024), '24 MB');
  });
});

describe('tutorServiceManagement', () => {
  test('service editor returns only to its own listing with filters and scroll key', () => {
    const value = { path: '/tutor/services?status=Draft&search=To%C3%A1n', key: 'listing-key' };
    assert.deepEqual(serviceListingReturn({ serviceReturn: value }), value);
    for (const path of ['https://example.com', '//example.com', '/tutor/services/new', '/student/wallet']) {
      assert.deepEqual(serviceListingReturn({ serviceReturn: { path } }), { path: '/tutor/services' });
    }
    assert.deepEqual(serviceListingReturn(null), { path: '/tutor/services' });
  });

  test('clearing optional fields in the editor sends explicit empty values for PATCH', () => {
    const payload = buildServicePayload(createInitialFormState(), { mode: 'update' });
    for (const key of ['learningScope', 'expectedOutcome', 'trialVideoUrl', 'shortDescription', 'coverImageUrl']) assert.equal(payload[key], '');
    for (const key of ['tags', 'curriculum', 'targetAudience', 'prerequisites', 'faqs']) assert.deepEqual(payload[key], []);
  });

  test('editing hydrates real curriculum and preserves terms while omitting every published-only locked field', () => {
    const service = {
      subjectId: 'math', title: 'Course with real content', description: 'A detailed description for the course.',
      totalSessions: 15, sessionDurationMinutes: 90, price: 3450000,
      tags: ['Math', 'THPT'], shortDescription: 'Short description', coverImageUrl: 'https://example.com/course.jpg',
      curriculum: [{ title: 'Lesson one', keyTopics: ['Algebra', 'Practice'], durationMinutes: 90 }],
      targetAudience: ['Grade 12'], prerequisites: ['Algebra'], faqs: [{ question: 'When?', answer: 'By agreement.' }],
    };
    const form = serviceToForm(service);
    const draft = buildServicePayload(form, { mode: 'update' });
    assert.equal(draft.price, service.price);
    assert.equal(draft.totalSessions, service.totalSessions);
    assert.deepEqual(draft.curriculum[0].keyTopics, service.curriculum[0].keyTopics);
    assert.deepEqual(draft.targetAudience, service.targetAudience);
    assert.deepEqual(draft.faqs, service.faqs);
    const published = buildServicePayload(form, { mode: 'update', lockCommercialTerms: true });
    for (const field of ['price', 'totalSessions', 'sessionDurationMinutes', 'shortDescription', 'tags', 'coverImageUrl']) {
      assert.equal(Object.hasOwn(published, field), false, field);
    }
    assert.equal(published.title, service.title);
    assert.deepEqual(published.curriculum, draft.curriculum);
  });
  test('wizard step and final validation pinpoint exact fields for trimmed boundaries, zero price and incomplete FAQs', () => {
    const base = {
      ...createInitialFormState('sub-1'),
      title: '  Toán  ',
      description: '1234567890123456789',
    };
    // Trimmed title length 4 fails; 5 passes title check and advances to description check.
    assert.equal(validateWizardStep(1, base)?.fieldId, 'service-title');
    assert.equal(validateWizardStep(1, base)?.step, 1);

    const validTitle = { ...base, title: '  Toán1  ' };
    // Trimmed description length 19 fails on service-desc; 20 passes step 1.
    assert.equal(validateWizardStep(1, validTitle)?.fieldId, 'service-desc');
    const validStep1 = { ...validTitle, description: '  12345678901234567890  ' };
    assert.equal(validateWizardStep(1, validStep1), null);

    // Step 3 price 0 fails on service-price; positive price passes.
    assert.equal(validateWizardStep(3, { ...validStep1, price: 0 })?.fieldId, 'service-price');
    assert.equal(validateWizardStep(3, { ...validStep1, totalSessions: 0 })?.fieldId, 'service-sessions');
    assert.equal(validateWizardStep(3, validStep1), null);

    // Step 5 catches incomplete FAQ and points back to step 2 exact input.
    const missingAnswer = { ...validStep1, faqs: [{ question: 'Học online qua đâu?', answer: '   ' }] };
    assert.equal(validateWizardStep(2, missingAnswer), null);
    assert.deepEqual(
      { step: validateWizardForm(missingAnswer)?.step, fieldId: validateWizardForm(missingAnswer)?.fieldId },
      { step: 2, fieldId: 'service-faq-0-a' },
    );

    const missingQuestion = { ...validStep1, faqs: [{ question: '', answer: 'Qua Google Meet' }] };
    assert.equal(validateWizardForm(missingQuestion)?.fieldId, 'service-faq-0-q');

    const completeFaq = { ...validStep1, faqs: [{ question: 'Học qua đâu?', answer: 'Qua Meet' }] };
    assert.equal(validateWizardForm(completeFaq), null);
  });
});

describe('reviewSummary', () => {
  test('a stale 4.9 average with zero or absent reviews cannot produce a star rating', () => {
    for (const count of [0, undefined, null, -1, '0']) {
      assert.deepEqual(reviewSummary(4.9, count), { rating: null, total: 0, hasRating: false });
    }
  });

  test('real review counts and valid averages remain visible, including serialized numbers', () => {
    assert.deepEqual(reviewSummary('4.9', '10'), { rating: 4.9, total: 10, hasRating: true });
    assert.equal(reviewSummary(1, 1).hasRating, true);
    assert.equal(reviewSummary(5, 1).hasRating, true);
  });

  test('invalid averages and fractional review counts cannot display a score', () => {
    for (const average of [null, undefined, 0, 6, -1, 'invalid']) assert.equal(reviewSummary(average, 10).hasRating, false);
    assert.equal(reviewSummary(null, 10).total, 10, 'an unavailable score must not erase a known review count');
    assert.equal(reviewSummary(4.9, 0.5).hasRating, false);
  });
});

describe('marketplaceHelpers', () => {
  test('formatRating always returns one decimal with a Vietnamese comma', () => {
    assert.equal(formatRating(4.8), '4,8');
    assert.equal(formatRating(4.86), '4,9');
    assert.equal(formatRating('4.8'), '4,8');
    assert.equal(formatRating(0), '0,0');
    assert.equal(formatRating(null), '0,0');
    assert.equal(formatRating(undefined), '0,0');
    assert.equal(formatRating('not-a-number'), '0,0');
  });

  test('getPaginationRange clamps the visible range to the result count', () => {
    assert.deepEqual(getPaginationRange(1, 12, 142), { start: 1, end: 12 });
    assert.deepEqual(getPaginationRange(2, 12, 142), { start: 13, end: 24 });
    assert.deepEqual(getPaginationRange(12, 12, 142), { start: 133, end: 142 });
    assert.deepEqual(getPaginationRange(99, 12, 142), { start: 142, end: 142 });
    assert.deepEqual(getPaginationRange(0, 12, 142), { start: 1, end: 12 });
    assert.deepEqual(getPaginationRange(1, 12, 0), { start: 0, end: 0 });
  });

  test('formatCount uses Vietnamese grouping and handles empty values', () => {
    assert.equal(formatCount(142), '142');
    assert.equal(formatCount(1240), '1.240');
    assert.equal(formatCount(0), '0');
    assert.equal(formatCount(null), '0');
  });
});
