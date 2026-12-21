export const labels = { educations: 'Học vấn', certifications: 'Chứng chỉ', experiences: 'Kinh nghiệm' };
export const studies = { Studying: 'Đang học', Graduated: 'Đã tốt nghiệp', Discontinued: 'Đã ngừng học' };

export function describeEntry(item) {
  if (item.organization) return [item.organization, item.startDate, item.endDate || 'Hiện tại'].join(' · ');
  return [item.institution, studies[item.studyStatus], item.startYear, item.endYear, item.score,
    item.issuedAt && 'Cấp ngày ' + item.issuedAt, item.expiresAt && 'Hết hạn ' + item.expiresAt].filter(Boolean).join(' · ');
}

export function resumePayload(kind, values, previous, evidenceMediaId) {
  if (kind === 'experiences') {
    return { organization: values.organization.trim(), position: values.position.trim(),
      description: values.description.trim() || null, startDate: values.startDate, endDate: values.endDate || null };
  }
  const common = { institution: values.institution.trim(), evidenceMediaId,
    replacesId: previous?.status === 'Approved' ? previous.id : previous?.replacesId || null };
  if (kind === 'educations') return { ...common, major: values.major.trim(), degreeLevel: values.degreeLevel.trim(),
    studyStatus: values.studyStatus, startYear: Number(values.startYear),
    endYear: values.studyStatus === 'Studying' ? null : Number(values.endYear) };
  return { ...common, title: values.title.trim(), score: values.score.trim() || null,
    issuedAt: values.issuedAt, expiresAt: values.expiresAt || null };
}
