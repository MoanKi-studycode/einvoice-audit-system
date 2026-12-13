const problemDetailTranslations: Readonly<Record<string, string>> = {
  AUDIT_RUN_CONFLICT:
    'Một lượt kiểm tra khác của hóa đơn này vừa được lưu cùng lúc. Vui lòng tải lại hóa đơn và thử lại nếu cần.',
  SESSION_REVOKED:
    'Phiên đăng nhập đã bị thu hồi do tài khoản bị khóa, bị xóa hoặc thay đổi quyền. Vui lòng đăng nhập lại.',
  REFRESH_TOKEN_REUSED:
    'Phiên đăng nhập bị sử dụng ở nơi khác nên đã bị thu hồi toàn bộ. Vui lòng đăng nhập lại.',
  CANNOT_DELETE_SELF: 'Bạn không thể tự xóa tài khoản quản trị của chính mình.',
  CANNOT_DEACTIVATE_SELF: 'Bạn không thể tự khóa tài khoản quản trị của chính mình.',
  REFERENCED_RECORD_NOT_FOUND:
    'Không thể lưu vì bản ghi liên quan (hóa đơn, công ty hoặc người dùng) không tồn tại hoặc đã bị xóa. Vui lòng tải lại trang và kiểm tra lại.',
  UPLOAD_BATCH_TOO_LARGE:
    'Tổng dung lượng sau giải nén của tất cả tệp và gói ZIP trong lần tải lên vượt giới hạn an toàn. Toàn bộ lô đã bị từ chối, hãy chia nhỏ thành nhiều lần tải lên.',
  UPLOAD_BATCH_TOO_MANY_FILES:
    'Tổng số tệp (kể cả các tệp bên trong gói ZIP) của lần tải lên vượt giới hạn cho phép. Toàn bộ lô đã bị từ chối, hãy chia nhỏ thành nhiều lần tải lên.',
};

export function translateProblemDetail(errorCode: string, detail: string): string {
  return problemDetailTranslations[errorCode] ?? detail;
}
