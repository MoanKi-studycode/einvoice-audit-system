const problemDetailTranslations: Readonly<Record<string, string>> = {
  AUDIT_RUN_CONFLICT:
    'Một lượt kiểm tra khác của hóa đơn này vừa được lưu cùng lúc. Vui lòng tải lại hóa đơn và thử lại nếu cần.',
  REFERENCED_RECORD_NOT_FOUND:
    'Không thể lưu vì bản ghi liên quan (hóa đơn, công ty hoặc người dùng) không tồn tại hoặc đã bị xóa. Vui lòng tải lại trang và kiểm tra lại.',
};

export function translateProblemDetail(errorCode: string, detail: string): string {
  return problemDetailTranslations[errorCode] ?? detail;
}
