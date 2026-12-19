import { useEffect } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { RadarChartOutlined, SaveOutlined } from '@ant-design/icons';
import { Alert, Button, Card, Col, DatePicker, Form, InputNumber, Row, Select, Space, TimePicker, Typography, message } from 'antd';
import dayjs, { type Dayjs } from 'dayjs';
import { adminApi } from '../../api/endpoints/admin';
import type { RiskThresholdsDto, WorkingWeek } from '../../types';

interface RiskThresholdsFormValues {
  cashlessThresholdVnd: number;
  workingWeek: WorkingWeek;
  publicHolidays?: Dayjs[] | null;
  replacedAdjustedRatioThresholdPct: number;
  officeHours: [Dayjs, Dayjs];
  offHoursRatioThresholdPct: number;
}

const WORKING_WEEK_OPTIONS: { value: WorkingWeek; label: string }[] = [
  { value: 'MON_FRI', label: 'Thứ Hai đến thứ Sáu' },
  { value: 'MON_SAT', label: 'Thứ Hai đến thứ Bảy' },
];

const parseTime = (value: string): Dayjs => dayjs(`2000-01-01T${value}`);

export function RiskThresholdsCard() {
  const queryClient = useQueryClient();
  const [form] = Form.useForm<RiskThresholdsFormValues>();
  const { data, isLoading, isError, refetch } = useQuery({
    queryKey: ['admin-risk-thresholds'],
    queryFn: () => adminApi.getRiskThresholds(),
  });

  useEffect(() => {
    if (data) {
      form.setFieldsValue({
        cashlessThresholdVnd: data.cashlessThresholdVnd,
        workingWeek: data.workingWeek,
        publicHolidays: data.publicHolidays.map((day) => dayjs(day)),
        replacedAdjustedRatioThresholdPct: data.replacedAdjustedRatioThresholdPct,
        officeHours: [parseTime(data.officeHoursStart), parseTime(data.officeHoursEnd)],
        offHoursRatioThresholdPct: data.offHoursRatioThresholdPct,
      });
    }
  }, [data, form]);

  const updateMutation = useMutation({
    mutationFn: (payload: RiskThresholdsDto) => adminApi.updateRiskThresholds(payload),
    onSuccess: (updated) => {
      queryClient.setQueryData(['admin-risk-thresholds'], updated);
      void queryClient.invalidateQueries({ queryKey: ['tax-risk-radar'] });
      message.success('Đã lưu ngưỡng rủi ro.');
    },
  });

  const handleSubmit = (values: RiskThresholdsFormValues) => {
    updateMutation.mutate({
      cashlessThresholdVnd: values.cashlessThresholdVnd,
      workingWeek: values.workingWeek,
      publicHolidays: (values.publicHolidays ?? []).map((day) => day.format('YYYY-MM-DD')),
      replacedAdjustedRatioThresholdPct: values.replacedAdjustedRatioThresholdPct,
      officeHoursStart: values.officeHours[0].format('HH:mm:00'),
      officeHoursEnd: values.officeHours[1].format('HH:mm:00'),
      offHoursRatioThresholdPct: values.offHoursRatioThresholdPct,
    });
  };

  return (
    <Card
      loading={isLoading}
      title={
        <Space>
          <RadarChartOutlined />
          <span>Ngưỡng rủi ro</span>
        </Space>
      }
    >
      {isError ? (
        <Alert
          type="error"
          showIcon
          message="Không tải được ngưỡng rủi ro."
          action={<Button onClick={() => void refetch()}>Thử lại</Button>}
        />
      ) : (
        <Form<RiskThresholdsFormValues> form={form} layout="vertical" onFinish={handleSubmit}>
          <Typography.Paragraph type="secondary">
            Áp dụng cho Radar rủi ro thuế. Đổi ngưỡng không chạy lại hậu kiểm và không đổi trạng thái hóa đơn.
          </Typography.Paragraph>
          <Row gutter={16}>
            <Col xs={24} sm={12} md={8}>
              <Form.Item
                label="Ngưỡng thanh toán tiền mặt (VND)"
                name="cashlessThresholdVnd"
                rules={[{ required: true, message: 'Vui lòng nhập ngưỡng thanh toán tiền mặt' }]}
              >
                <InputNumber<number>
                  min={1}
                  max={1_000_000_000}
                  step={1_000_000}
                  precision={0}
                  formatter={(value) => (value === undefined ? '' : String(value).replace(/\B(?=(\d{3})+(?!\d))/g, '.'))}
                  parser={(value) => Number((value ?? '').replace(/\D/g, ''))}
                  style={{ width: '100%' }}
                />
              </Form.Item>
            </Col>
            <Col xs={24} sm={12} md={8}>
              <Form.Item
                label="Tỷ lệ thay thế, điều chỉnh (%)"
                name="replacedAdjustedRatioThresholdPct"
                rules={[{ required: true, message: 'Vui lòng nhập ngưỡng tỷ lệ thay thế, điều chỉnh' }]}
              >
                <InputNumber<number> min={1} max={100} style={{ width: '100%' }} />
              </Form.Item>
            </Col>
            <Col xs={24} sm={12} md={8}>
              <Form.Item
                label="Tỷ lệ ký ngoài giờ (%)"
                name="offHoursRatioThresholdPct"
                rules={[{ required: true, message: 'Vui lòng nhập ngưỡng tỷ lệ ký ngoài giờ' }]}
              >
                <InputNumber<number> min={1} max={100} style={{ width: '100%' }} />
              </Form.Item>
            </Col>
            <Col xs={24} sm={12} md={8}>
              <Form.Item label="Lịch làm việc" name="workingWeek" rules={[{ required: true, message: 'Vui lòng chọn lịch làm việc' }]}>
                <Select<WorkingWeek> options={WORKING_WEEK_OPTIONS} />
              </Form.Item>
            </Col>
            <Col xs={24} sm={12} md={8}>
              <Form.Item label="Giờ làm việc" name="officeHours" rules={[{ required: true, message: 'Vui lòng chọn giờ làm việc' }]}>
                <TimePicker.RangePicker format="HH:mm" allowClear={false} needConfirm={false} style={{ width: '100%' }} />
              </Form.Item>
            </Col>
            <Col xs={24}>
              <Form.Item
                label="Ngày nghỉ lễ"
                name="publicHolidays"
                tooltip="Các ngày này không tính là ngày làm việc khi xét thời hạn ký. Nhập cả ngày nghỉ bù."
              >
                <DatePicker multiple format="DD/MM/YYYY" maxTagCount="responsive" style={{ width: '100%' }} />
              </Form.Item>
            </Col>
          </Row>
          <Button type="primary" htmlType="submit" icon={<SaveOutlined />} loading={updateMutation.isPending}>
            Lưu ngưỡng rủi ro
          </Button>
        </Form>
      )}
    </Card>
  );
}
