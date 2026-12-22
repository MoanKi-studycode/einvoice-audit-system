import { useEffect } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { SaveOutlined, SettingOutlined } from '@ant-design/icons';
import {
  Alert,
  Button,
  Card,
  Col,
  Divider,
  Form,
  Input,
  InputNumber,
  Row,
  Select,
  Space,
  Spin,
  Switch,
  Typography,
  message,
} from 'antd';
import { adminApi } from '../../api/endpoints/admin';
import type { UpdateCompanyRequest, VatMethod } from '../../types';
import { formatDateTimeVn } from '../../utils/format';
import { RiskThresholdsCard } from './RiskThresholdsCard';

interface CompanyFormValues {
  name: string;
  taxCode: string;
  legacyTaxCode?: string;
  address?: string;
  roundingTolerance: number;
  priceSpikeThresholdPct: number;
  certExpiryAlertDays: string[];
  maskSensitiveFieldsForOwner: boolean;
  vatMethod: VatMethod;
}

const VAT_METHOD_OPTIONS: { value: VatMethod; label: string }[] = [
  { value: 'DEDUCTION', label: 'Phương pháp khấu trừ' },
  { value: 'DIRECT', label: 'Phương pháp trực tiếp' },
];

export function CompanySettingsPage() {
  const queryClient = useQueryClient();
  const [form] = Form.useForm<CompanyFormValues>();

  const { data: company, isLoading } = useQuery({
    queryKey: ['admin-company'],
    queryFn: () => adminApi.getCompany(),
  });

  useEffect(() => {
    if (company) {
      form.setFieldsValue({
        name: company.name,
        taxCode: company.taxCode,
        legacyTaxCode: company.legacyTaxCode ?? '',
        address: company.address ?? '',
        roundingTolerance: company.settings.roundingTolerance,
        priceSpikeThresholdPct: company.settings.priceSpikeThresholdPct,
        certExpiryAlertDays: company.settings.certExpiryAlertDays.map(String),
        maskSensitiveFieldsForOwner: company.settings.maskSensitiveFieldsForOwner,
        vatMethod: company.settings.vatMethod ?? 'DEDUCTION',
      });
    }
  }, [company, form]);

  const updateMutation = useMutation({
    mutationFn: (payload: UpdateCompanyRequest) => adminApi.updateCompany(payload),
    onSuccess: (updated) => {
      queryClient.setQueryData(['admin-company'], updated);
      message.success('Đã lưu thông tin doanh nghiệp và cấu hình hệ thống.');
    },
  });

  const handleSubmit = (values: CompanyFormValues) => {
    const parsedDays = values.certExpiryAlertDays
      .map((d) => Number.parseInt(d, 10))
      .filter((n) => Number.isInteger(n) && n > 0 && n <= 365);

    const payload: UpdateCompanyRequest = {
      name: values.name.trim(),
      taxCode: values.taxCode.trim(),
      legacyTaxCode: values.legacyTaxCode?.trim() || null,
      address: values.address?.trim() || null,
      settings: {
        roundingTolerance: values.roundingTolerance,
        priceSpikeThresholdPct: values.priceSpikeThresholdPct,
        certExpiryAlertDays: parsedDays.length > 0 ? parsedDays : [30, 14, 7],
        maskSensitiveFieldsForOwner: values.maskSensitiveFieldsForOwner,
        vatMethod: values.vatMethod,
      },
    };

    updateMutation.mutate(payload);
  };

  if (isLoading || !company) {
    return (
      <div style={{ padding: 64, textAlign: 'center' }}>
        <Spin size="large" tip="Đang tải thông tin doanh nghiệp..." />
      </div>
    );
  }

  return (
    <Space direction="vertical" size="middle" style={{ width: '100%' }}>
      <Card
        title={
          <Space>
            <SettingOutlined />
            <span>Thông tin Doanh nghiệp / Hộ kinh doanh &amp; Cấu hình hệ thống</span>
          </Space>
        }
        extra={
          <Typography.Text type="secondary">
            Cập nhật gần nhất: {formatDateTimeVn(company.updatedAt)}
          </Typography.Text>
        }
      >
        <Form<CompanyFormValues> form={form} layout="vertical" onFinish={handleSubmit}>
          <Typography.Title level={5}>1. Hồ sơ pháp lý</Typography.Title>
          <Row gutter={16}>
            <Col xs={24} md={12}>
              <Form.Item
                label="Tên doanh nghiệp / Hộ kinh doanh"
                name="name"
                rules={[{ required: true, message: 'Vui lòng nhập tên đơn vị' }]}
              >
                <Input placeholder="VD: Hộ kinh doanh Nguyễn Văn A" />
              </Form.Item>
            </Col>
            <Col xs={24} sm={12} md={6}>
              <Form.Item
                label="Mã số thuế / CCCD 12 số"
                name="taxCode"
                rules={[{ required: true, message: 'Vui lòng nhập MST' }]}
              >
                <Input placeholder="10 hoặc 12 chữ số" />
              </Form.Item>
            </Col>
            <Col xs={24} sm={12} md={6}>
              <Form.Item
                label="MST 10 số cũ (nếu có)"
                name="legacyTaxCode"
                tooltip="Dùng để ánh xạ tự động với chứng thư số cũ 10 số khi hóa đơn ghi CCCD 12 số."
              >
                <Input placeholder="VD: 0101234567" />
              </Form.Item>
            </Col>
            <Col xs={24}>
              <Form.Item label="Địa chỉ trụ sở" name="address">
                <Input placeholder="Địa chỉ đăng ký kinh doanh" />
              </Form.Item>
            </Col>
          </Row>

          <Divider />

          <Typography.Title level={5}>2. Phương pháp tính thuế GTGT</Typography.Title>
          {!company.settings.vatMethodConfigured && (
            <Alert
              type="warning"
              showIcon
              style={{ marginBottom: 16 }}
              message="Công ty chưa chọn phương pháp tính thuế GTGT"
              description="Hệ thống đang tạm coi là phương pháp khấu trừ. Vui lòng chọn đúng phương pháp đã đăng ký với cơ quan thuế rồi bấm Lưu cấu hình."
            />
          )}
          <Row gutter={16}>
            <Col xs={24} md={12}>
              <Form.Item
                label="Phương pháp tính thuế GTGT"
                name="vatMethod"
                tooltip="Chỉ phương pháp khấu trừ mới được trừ thuế GTGT đầu vào. Dùng cho Bảng ước tính khấu trừ GTGT."
                rules={[{ required: true, message: 'Vui lòng chọn phương pháp tính thuế' }]}
              >
                <Select options={VAT_METHOD_OPTIONS} />
              </Form.Item>
            </Col>
          </Row>

          <Divider />

          <Typography.Title level={5}>3. Quy tắc kiểm tra &amp; Bảo mật dữ liệu</Typography.Title>
          <Row gutter={16}>
            <Col xs={24} sm={12} md={6}>
              <Form.Item
                label="Sai số làm tròn cho phép (VND)"
                name="roundingTolerance"
                rules={[{ required: true, message: 'Vui lòng nhập sai số làm tròn' }]}
              >
                <InputNumber<number> min={0} max={1000} style={{ width: '100%' }} />
              </Form.Item>
            </Col>
            <Col xs={24} sm={12} md={6}>
              <Form.Item
                label="Ngưỡng biến động giá (%)"
                name="priceSpikeThresholdPct"
                rules={[{ required: true, message: 'Vui lòng nhập ngưỡng biến động giá' }]}
              >
                <InputNumber<number> min={1} max={1000} style={{ width: '100%' }} />
              </Form.Item>
            </Col>
            <Col xs={24} md={12}>
              <Form.Item
                label="Các mốc ngày cảnh báo hết hạn chữ ký số"
                name="certExpiryAlertDays"
                rules={[{ required: true, message: 'Chọn ít nhất 1 mốc ngày cảnh báo' }]}
              >
                <Select
                  mode="tags"
                  placeholder="VD: 30, 14, 7"
                  options={[
                    { value: '60', label: '60 ngày' },
                    { value: '30', label: '30 ngày' },
                    { value: '14', label: '14 ngày' },
                    { value: '7', label: '7 ngày' },
                    { value: '3', label: '3 ngày' },
                  ]}
                />
              </Form.Item>
            </Col>
            <Col xs={24}>
              <Form.Item
                label="Che thông tin nhạy cảm (CCCD 12 số & STK ngân hàng) đối với vai trò Quản lý (xem báo cáo)"
                name="maskSensitiveFieldsForOwner"
                valuePropName="checked"
              >
                <Switch checkedChildren="Bật che dữ liệu" unCheckedChildren="Tắt" />
              </Form.Item>
            </Col>
          </Row>

          <Button type="primary" htmlType="submit" icon={<SaveOutlined />} loading={updateMutation.isPending} size="large">
            Lưu cấu hình
          </Button>
        </Form>
      </Card>
      <RiskThresholdsCard />
    </Space>
  );
}
