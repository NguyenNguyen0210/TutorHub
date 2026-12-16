export const MIN_DESCRIPTION_LENGTH = 20;
export const MAX_DESCRIPTION_LENGTH = 2000;

export function descriptionError(description) {
  const length = description.trim().length;
  if (length < MIN_DESCRIPTION_LENGTH) return `Vui lòng mô tả ít nhất ${MIN_DESCRIPTION_LENGTH} ký tự để TutorHub có đủ thông tin xem xét.`;
  if (length > MAX_DESCRIPTION_LENGTH) return `Mô tả không được vượt quá ${MAX_DESCRIPTION_LENGTH} ký tự.`;
  return '';
}
