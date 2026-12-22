import type { PaymentConfirmationStatus } from '../../types';

export const PAYMENT_CONFIRMATION_LABELS: Record<PaymentConfirmationStatus, { color: string; label: string }> = {
  UNVERIFIED: { color: 'default', label: 'Chưa xác nhận' },
  CONFIRMED_NON_CASH: { color: 'green', label: 'Đã có chứng từ không dùng tiền mặt' },
  CONFIRMED_CASH: { color: 'red', label: 'Đã thanh toán bằng tiền mặt' },
};

export const PAYMENT_CONFIRMATION_OPTIONS = (
  Object.keys(PAYMENT_CONFIRMATION_LABELS) as PaymentConfirmationStatus[]
).map((value) => ({
  value,
  label: value === 'UNVERIFIED' ? 'Hủy xác nhận (về Chưa xác nhận)' : PAYMENT_CONFIRMATION_LABELS[value].label,
}));
