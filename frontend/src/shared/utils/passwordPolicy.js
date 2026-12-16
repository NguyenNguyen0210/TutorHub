const utf8 = new TextEncoder();

// Match the API's UTF-16 minimum and BCrypt byte cap only when setting a new password.
export function newPasswordLengthError(password) {
  if (password.length < 8) return 'Mật khẩu cần tối thiểu 8 ký tự.';
  if (utf8.encode(password).byteLength > 72) return 'Mật khẩu không được vượt quá 72 byte UTF-8. Ký tự có dấu và emoji có thể chiếm nhiều byte.';
  return '';
}
