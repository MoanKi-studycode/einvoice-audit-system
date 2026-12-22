import { useEffect } from 'react';
import { useMutation, useQueryClient } from '@tanstack/react-query';
import { Alert, DatePicker, Form, Input, Modal, Select, Typography, message } from 'antd';
import dayjs, { type Dayjs } from 'dayjs';
import { invoicesApi } from '../../api/endpoints/invoices';
import type { PaymentConfirmationDto, PaymentConfirmationStatus } from '../../types';
import { PAYMENT_CONFIRMATION_OPTIONS } from './paymentConfirmationLabels';

interface PaymentConfirmationFormValues {
  status: PaymentConfirmationStatus;
  reference?: string;
  paymentDate?: Dayjs | null;
  note?: string;
}

interface PaymentConfirmationModalProps {
  open: boolean;
  invoiceIds: string[];
  current?: PaymentConfirmationDto | null;
  onClose: () => void;
  onSaved?: () => void;
}

export function PaymentConfirmationModal({ open, invoiceIds, current, onClose, onSaved }: PaymentConfirmationModalProps) {
  const queryClient = useQueryClient();
  const [form] = Form.useForm<PaymentConfirmationFormValues>();
  const status = Form.useWatch('status', form);

  useEffect(() => {
    if (open) {
      form.setFieldsValue({
        status: current && current.status !== 'UNVERIFIED' ? current.status : 'CONFIRMED_NON_CASH',
        reference: current?.reference ?? '',
        paymentDate: current?.paymentDate ? dayjs(current.paymentDate) : null,
        note: current?.note ?? '',
      });
    }
  }, [open, current, form]);

  const mutation = useMutation({
    mutationFn: (values: PaymentConfirmationFormValues) =>
      invoicesApi.updatePaymentConfirmations({
        invoiceIds,
        status: values.status,
        reference: values.status === 'UNVERIFIED' ? null : values.reference?.trim() || null,
        paymentDate:
          values.status === 'UNVERIFIED' || !values.paymentDate ? null : values.paymentDate.format('YYYY-MM-DD'),
        note: values.status === 'UNVERIFIED' ? null : values.note?.trim() || null,
      }),
    onSuccess: (result) => {
      message.success(
        result.changedCount === 0
          ? 'Không có thay đổi nào cần lưu.'
          : `Đã cập nhật chứng từ thanh toán cho ${result.changedCount} hóa đơn.`,
      );
      for (const invoiceId of invoiceIds) {
        void queryClient.invalidateQueries({ queryKey: ['invoice', invoiceId] });
      }
      void queryClient.invalidateQueries({ queryKey: ['vat-estimate'] });
      void queryClient.invalidateQueries({ queryKey: ['tax-risk-radar'] });
      onSaved?.();
      onClose();
    },
  });

  const requiresVoucher = status === 'CONFIRMED_NON_CASH';
  const isReset = status === 'UNVERIFIED';

  return (
    <Modal
      open={open}
      title={
        invoiceIds.length > 1
          ? `Xác nhận chứng từ thanh toán cho ${invoiceIds.length} hóa đơn`
          : 'Xác nhận chứng từ thanh toán'
      }
      okText="Lưu xác nhận"
      cancelText="Hủy"
      onCancel={onClose}
      onOk={() => form.submit()}
      confirmLoading={mutation.isPending}
      destroyOnClose
    >
      <Typography.Paragraph type="secondary">
        Ghi nhận chứng từ thanh toán thực tế mà kế toán đang giữ (ủy nhiệm chi, sao kê, phiếu chi). Thông tin này không
        thay đổi kết quả hậu kiểm hóa đơn.
      </Typography.Paragraph>
      <Form<PaymentConfirmationFormValues> form={form} layout="vertical" onFinish={(values) => mutation.mutate(values)}>
        <Form.Item label="Trạng thái" name="status" rules={[{ required: true, message: 'Vui lòng chọn trạng thái' }]}>
          <Select options={PAYMENT_CONFIRMATION_OPTIONS} />
        </Form.Item>
        {!isReset && (
          <>
            <Form.Item
              label="Mã chứng từ / Số ủy nhiệm chi"
              name="reference"
              rules={[
                { required: requiresVoucher, whitespace: true, message: 'Vui lòng nhập mã chứng từ thanh toán' },
                { max: 100, message: 'Không được vượt quá 100 ký tự' },
              ]}
            >
              <Input placeholder="VD: UNC-2026-001" />
            </Form.Item>
            <Form.Item
              label="Ngày thanh toán"
              name="paymentDate"
              rules={[{ required: requiresVoucher, message: 'Vui lòng chọn ngày thanh toán' }]}
            >
              <DatePicker
                format="DD/MM/YYYY"
                style={{ width: '100%' }}
                disabledDate={(date) => date.isAfter(dayjs(), 'day')}
              />
            </Form.Item>
            <Form.Item label="Ghi chú" name="note" rules={[{ max: 500, message: 'Không được vượt quá 500 ký tự' }]}>
              <Input.TextArea rows={3} placeholder="VD: trả làm 2 lần, lần 2 ngày 15/12" />
            </Form.Item>
          </>
        )}
        {status === 'CONFIRMED_CASH' && (
          <Alert
            type="warning"
            showIcon
            message="Hóa đơn mua vào đạt ngưỡng thanh toán không dùng tiền mặt (mặc định 5 triệu đồng, đã gồm thuế GTGT) mà trả bằng tiền mặt thì không đủ điều kiện khấu trừ thuế GTGT đầu vào theo Điều 26 Nghị định 181/2025/NĐ-CP."
          />
        )}
        {isReset && (
          <Alert
            type="info"
            showIcon
            message="Xác nhận hiện tại sẽ được lưu vào lịch sử và hóa đơn trở về trạng thái Chưa xác nhận."
          />
        )}
      </Form>
    </Modal>
  );
}
