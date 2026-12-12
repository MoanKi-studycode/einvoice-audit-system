import type { AuditCheckCode, AuditCheckStatus, AuditStatus, InvoiceDirection } from '../types';

export interface FilterOption<T extends string> {
  value: T;
  label: string;
}

export const AUDIT_STATUS_OPTIONS: FilterOption<AuditStatus>[] = [
  { value: 'VERIFIED', label: 'Đã xác thực' },
  { value: 'WARNING', label: 'Cảnh báo' },
  { value: 'INVALID', label: 'Không hợp lệ' },
  { value: 'PENDING_XML', label: 'Chờ XML gốc' },
  { value: 'MANUAL_REVIEW', label: 'Cần nhập thủ công' },
];

export const AUDIT_CHECK_STATUS_OPTIONS: FilterOption<AuditCheckStatus>[] = [
  { value: 'PASS', label: 'Đạt' },
  { value: 'WARNING', label: 'Cảnh báo' },
  { value: 'FAIL', label: 'Không đạt' },
  { value: 'UNVERIFIED_EXTERNAL', label: 'Chưa tra cứu được' },
];

export const AUDIT_CHECK_CODE_OPTIONS: FilterOption<AuditCheckCode>[] = [
  { value: 'SIGNATURE', label: 'Chữ ký số người bán' },
  { value: 'SIGNING_TIME', label: 'Thời điểm ký số' },
  { value: 'CA_CHAIN', label: 'Hiệu lực chứng thư số' },
  { value: 'MATH', label: 'Công thức & Thuế GTGT' },
  { value: 'TAX_CODE', label: 'Tra cứu MST đối tác' },
  { value: 'PDF_CROSSCHECK', label: 'Đối chiếu nội dung PDF ↔ XML' },
];

export const DIRECTION_OPTIONS: FilterOption<InvoiceDirection>[] = [
  { value: 'INPUT', label: 'Hóa đơn đầu vào' },
  { value: 'OUTPUT', label: 'Hóa đơn đầu ra' },
];
