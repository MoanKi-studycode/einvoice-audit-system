import type { RiskRuleCode, RiskSeverity, UnevaluatedReason } from '../../types';

export const RISK_RULE_LABELS: Readonly<Record<RiskRuleCode, string>> = {
  TAX_CASHLESS_SINGLE: 'Hóa đơn từ ngưỡng phải thanh toán không dùng tiền mặt',
  TAX_SPLIT_INVOICE_DAY: 'Nhiều hóa đơn cùng người bán trong ngày, cộng lại vượt ngưỡng',
  TAX_LATE_SIGNING: 'Ký số sau ngày làm việc tiếp theo',
  TAX_POST_2025_CANCELLED: 'Hóa đơn ghi nhận đã hủy',
  ANOMALY_PRICE_SPIKE: 'Đơn giá biến động bất thường',
  ANOMALY_VENDOR_BEHAVIOR: 'Nhà cung cấp có dấu hiệu khác thường',
  ANOMALY_NUMBER_GAP: 'Dải số hóa đơn chưa liên tục',
};

export const RISK_SEVERITY_LABELS: Readonly<Record<RiskSeverity, string>> = {
  HIGH: 'Cao',
  MEDIUM: 'Trung bình',
  INFO: 'Tham khảo',
};

export const RISK_SEVERITY_COLORS: Readonly<Record<RiskSeverity, string>> = {
  HIGH: 'error',
  MEDIUM: 'warning',
  INFO: 'blue',
};

export const UNEVALUATED_REASON_LABELS: Readonly<Record<UnevaluatedReason, string>> = {
  AMOUNT_NOT_CONVERTED: 'không quy đổi được sang VND (thiếu tỷ giá), chưa xét ngưỡng tiền mặt và đơn giá',
  SIGNING_TIME_UNAVAILABLE: 'không có thời điểm ký đáng tin cậy, chưa xét thời hạn ký',
  PRICE_NOT_STABLE: 'có mặt hàng mà giá trước đây vốn dao động mạnh, không có mức giá ổn định để so sánh',
};

export function isRiskRuleCode(value: string | null): value is RiskRuleCode {
  return value !== null && Object.keys(RISK_RULE_LABELS).includes(value);
}

export function isRiskSeverity(value: string | null): value is RiskSeverity {
  return value !== null && Object.keys(RISK_SEVERITY_LABELS).includes(value);
}
