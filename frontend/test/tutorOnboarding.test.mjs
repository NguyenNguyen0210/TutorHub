import test, { describe } from 'node:test';
import assert from 'node:assert/strict';
import { avatarFileError, buildApplicationPayload, createInitialFormData, mergeRejectedApplication } from '../src/features/tutor-applications/components/applicationFormUtils.js';
import { LEARNING_FAQS } from '../src/content/learningFaqs.js';
import { BECOME_TUTOR_TESTIMONIALS } from '../src/content/becomeTutorTestimonials.js';
import { applicationManagementAction, accountStatusLabel } from '../src/features/tutor-applications/utils/tutorApplicationStatus.js';
import { getNavForRole } from '../src/shared/components/layout/navConfig.js';
import { buildTeachingSummary, classSchedulePath } from '../src/features/tutors/utils/tutorDashboard.js';
import { resumePayload, describeEntry } from '../src/features/tutor-resume/resume.js';
import { normalizeTutorProfile } from '../src/features/tutors/api/tutor.service.js';

describe('tutorApplication', () => {
  test('new applications do not prefill invented qualifications or achievements', () => {
    const form = createInitialFormData({ fullName: 'Applicant', email: 'applicant@test.local' });
    for (const key of ['university', 'major', 'certifications', 'achievements', 'methodology']) {
      assert.equal(form[key], '');
    }
    assert.deepEqual(form.degreeFiles, []);
    assert.equal('dob' in form, false);
    assert.equal('gender' in form, false);
  });

  test('application avatar selection matches the accepted formats and upload limit', () => {
    assert.equal(avatarFileError({ type: 'image/png', size: 1024 }), null);
    assert.ok(avatarFileError({ type: 'image/svg+xml', size: 1024 }));
    assert.ok(avatarFileError({ type: 'image/jpeg', size: 5 * 1024 * 1024 + 1 }));
  });

  test('submission preserves independent education fields and uploaded media IDs', () => {
    const form = { ...createInitialFormData({}), university: 'Example University', major: 'Physics',
      bio: 'My introduction', certifications: 'Submitted certificate', methodology: 'My method',
      achievements: 'My results', subjects: ['Physics'], grades: ['THPT'], experienceYears: 4 };
    const payload = buildApplicationPayload(form, ['owned-media-id']);
    assert.equal(payload.university, form.university);
    assert.equal(payload.certifications, form.certifications);
    assert.equal(payload.bio, form.bio);
    assert.equal(payload.methodology, form.methodology);
    assert.deepEqual(payload.documentIds, ['owned-media-id']);
    const restored = mergeRejectedApplication(createInitialFormData({}), {
      ...payload, documentsJson: JSON.stringify([{ mediaId: 'owned-media-id', title: 'Degree.pdf', format: 'application/pdf' }]),
    });
    assert.equal(restored.university, form.university);
    assert.equal(restored.degreeFiles[0].mediaId, 'owned-media-id');
  });

  test('shared policy FAQs and marketing content are available without a backend request', () => {
    assert.equal(LEARNING_FAQS.length, 3);
    assert.equal(BECOME_TUTOR_TESTIMONIALS.length, 4);
    assert.ok(LEARNING_FAQS.every(f => f.question && f.answer));
    assert.ok(BECOME_TUTOR_TESTIMONIALS.every(t => t.quote && t.name));
  });
});

describe('tutorApplicationStatus', () => {
  test('first-package CTA requires a confirmed empty list rather than a failed lookup', () => {
    assert.equal(applicationManagementAction([]).path, '/tutor/services/new');
    for (const value of [null, undefined, [{ id: 'existing-service' }]]) assert.equal(applicationManagementAction(value).path, '/tutor/services');
    assert.equal(accountStatusLabel('Active'), 'Đang hoạt động');
    assert.equal(accountStatusLabel(undefined), null);
  });

  test('approved tutors find their teaching profile through the account menu while pending/rejected stay in navigation', () => {
    const application = status => getNavForRole('Tutor', true, status).find(item => item.path === '/tutor/application');
    assert.equal(application('Approved'), undefined);
    assert.ok(application('Pending'));
    assert.equal(application('Rejected').attention, true);
    assert.ok(application(undefined));
    assert.equal(getNavForRole('Student', true, 'Approved').some(item => item.path === '/tutor/application'), false);
  });
});

describe('tutorDashboard', () => {
  const now = new Date(2026, 10, 3, 12).getTime();
  const time = hour => new Date(2026, 10, 3, hour).toISOString();
  const contract = (id, studentProfileId, status = 'Active') => ({ id, studentProfileId, studentName: 'Trùng tên', status, createdAt: time(8) });

  test('counts active learner IDs across multiple contracts; names and cancelled/completed classes do not inflate totals', () => {
    const result = buildTeachingSummary([contract('a', 'learner-1'), contract('b', 'learner-1'), contract('c', 'learner-2'), contract('d', 'learner-3', 'Cancelled'), contract('e', 'learner-4', 'Completed')], [], now);
    assert.equal(result.activeStudentCount, 2);
    assert.equal(result.classes.length, 3);
    assert.equal(result.pastClasses.length, 2);
  });

  test('groups unscheduled sessions by contract and chooses the next session number without mixing learners or closed classes', () => {
    const result = buildTeachingSummary([contract('a', 'x'), contract('b', 'y'), contract('c', 'z', 'Cancelled')], [
      { id: '1', enrollmentId: 'a', sessionNumber: 5, status: 'Unscheduled' },
      { id: '2', enrollmentId: 'a', sessionNumber: 2, status: 'Unscheduled' },
      { id: '3', enrollmentId: 'b', sessionNumber: 2, status: 'Unscheduled' },
      { id: '4', enrollmentId: 'c', sessionNumber: 1, status: 'Unscheduled' },
    ], now);
    assert.equal(result.pendingClasses.length, 2);
    assert.equal(result.unscheduledCount, 3);
    assert.equal(result.classes.find(item => item.id === 'a').nextUnscheduled.id, '2');
    assert.equal(result.classes.find(item => item.id === 'b').unscheduledCount, 1);
    assert.equal(classSchedulePath('contract-1'), '/tutor/schedule?tab=unscheduled&enrollmentId=contract-1');
  });

  test('upcoming includes an ongoing session, excludes past/cancelled sessions and closed contracts, and sorts by time', () => {
    const session = (id, start, end, status = 'Scheduled', enrollmentId = 'a') => ({ id, enrollmentId, startAt: time(start), endAt: time(end), status });
    const result = buildTeachingSummary([contract('a', 'x'), contract('b', 'y', 'Cancelled')], [
      session('later', 16, 17), session('past', 8, 9), session('ongoing', 11, 13), session('cancelled', 14, 15, 'Cancelled'),
      session('closed', 14, 15, 'Scheduled', 'b'), session('completed', 9, 10, 'Completed'),
    ], now);
    assert.deepEqual(result.upcoming.map(item => item.id), ['ongoing', 'later']);
    assert.equal(result.todayCount, 4);
  });

  test('empty dashboard has real zero values and no pending classes', () => {
    const result = buildTeachingSummary([], [], now);
    assert.equal(result.activeStudentCount, 0);
    assert.equal(result.todayCount, 0);
    assert.equal(result.unscheduledCount, 0);
    assert.deepEqual(result.upcoming, []);
  });
});

describe('tutorResume', () => {
  test('graduation replaces the original verified education and keeps supporting document private', () => {
    const degree = resumePayload('educations', { institution: ' FTU ', major: 'IT', degreeLevel: 'Bachelor',
      startYear: '2018', endYear: '2022', studyStatus: 'Graduated' }, { status: 'Approved', id: 'original' }, 'proof');
    assert.equal(degree.replacesId, 'original');
    assert.equal(degree.endYear, 2022);
    assert.equal(degree.evidenceMediaId, 'proof');
    assert.match(describeEntry(degree), /Đã tốt nghiệp/);
  });

  test('rejected revision resubmits against the original, not the rejected entry', () => {
    const entry = resumePayload('certifications', { title: 'IELTS', score: '8.5', institution: 'Issuer', issuedAt: '2025-01-01' },
      { id: 'rejected', status: 'Rejected', replacesId: 'original' }, 'new');
    assert.equal(entry.replacesId, 'original');
    assert.equal(entry.expiresAt, null);
  });

  test('ongoing self-reported work needs no review or evidence', () => {
    const job = resumePayload('experiences', { organization: 'Centre', position: 'Teacher', description: '', startDate: '2022-01-01' });
    assert.equal(job.endDate, null);
    assert.ok(!('evidenceMediaId' in job));
    assert.deepEqual(normalizeTutorProfile({ experiences: [job] }).experiences, [job]);
    assert.deepEqual(normalizeTutorProfile({}).experiences, []);
  });
});
