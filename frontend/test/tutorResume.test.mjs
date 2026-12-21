import test from 'node:test';
import assert from 'node:assert/strict';
import { resumePayload, describeEntry } from '../src/features/tutor-resume/resume.js';
import { normalizeTutorProfile } from '../src/features/tutors/api/tutor.service.js';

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
