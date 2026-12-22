import { useEffect, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { ApiOutlined, DeleteOutlined, MailOutlined, SaveOutlined } from '@ant-design/icons';
import {
  Alert,
  Button,
  Card,
  Col,
  DatePicker,
  Form,
  Input,
  InputNumber,
  Popconfirm,
  Row,
  Space,
  Spin,
  Switch,
  Tag,
  Typography,
  message,
} from 'antd';
import dayjs, { type Dayjs } from 'dayjs';
import { Link } from 'react-router-dom';
import { adminApi } from '../../api/endpoints/admin';
import type {
  EmailSyncConfigDto,
  EmailSyncConnectionTestResult,
  TestEmailSyncConnectionRequest,
  UpdateEmailSyncConfigRequest,
} from '../../types';
import { problemDetailTranslations } from '../../utils/apiErrorTranslator';
import { formatDateTimeVn } from '../../utils/format';

interface EmailSyncFormValues {
  host: string;
  port: number;
  username: string;
  password?: string;
  folder: string;
  syncFromDate: Dayjs;
  intervalMinutes: number;
  isEnabled: boolean;
}

const QUERY_KEY = ['admin-email-sync'];
const MICROSOFT_HOST = /(^|\.)(outlook\.com|office365\.com|outlook\.office\.com|hotmail\.com|live\.com)$/i;

const CREDENTIAL_ISSUES: Record<string, string> = {
  KEY_MISSING: 'Máy chủ chưa khai báo khóa mã hóa EMAIL_CREDENTIAL_KEY.',
  KEY_INVALID: 'Khóa mã hóa EMAIL_CREDENTIAL_KEY không hợp lệ (cần 32 byte ngẫu nhiên dạng base64, không dùng giá trị mẫu).',
};

function testFailureText(errorCode: string | null): string {
  const translation = errorCode ? problemDetailTranslations[errorCode] : undefined;
  return typeof translation === 'string' ? translation : 'Không kiểm tra được kết nối tới máy chủ mail.';
}

function sameAccount(config: EmailSyncConfigDto | undefined, host?: string, port?: number, username?: string): boolean {
  if (!config?.configured) {
    return false;
  }
  return (
    (host ?? '').trim().replace(/\.$/, '').toLowerCase() === (config.host ?? '') &&
    port === config.port &&
    (username ?? '').trim() === (config.username ?? '')
  );
}

export function EmailSyncPage() {
  const queryClient = useQueryClient();
  const [form] = Form.useForm<EmailSyncFormValues>();
  const [testResult, setTestResult] = useState<EmailSyncConnectionTestResult | null>(null);

  const { data: config, isLoading } = useQuery({
    queryKey: QUERY_KEY,
    queryFn: () => adminApi.getEmailSync(),
  });

  useEffect(() => {
    if (config) {
      form.setFieldsValue({
        host: config.host ?? '',
        port: config.port,
        username: config.username ?? '',
        password: '',
        folder: config.folder,
        syncFromDate: config.syncFromDate ? dayjs(config.syncFromDate) : dayjs(),
        intervalMinutes: config.intervalMinutes,
        isEnabled: config.isEnabled,
      });
    }
  }, [config, form]);

  const host = Form.useWatch('host', form);
  const port = Form.useWatch('port', form);
  const username = Form.useWatch('username', form);
  const password = Form.useWatch('password', form);
  const keepsStoredPassword = !password && sameAccount(config, host, port, username) && config?.hasPassword === true;
  const accountChanged = Boolean(config?.hasPassword) && !password && !sameAccount(config, host, port, username);
  const isMicrosoft = MICROSOFT_HOST.test((host ?? '').trim().replace(/\.$/, ''));

  const saveMutation = useMutation({
    mutationFn: (payload: UpdateEmailSyncConfigRequest) => adminApi.updateEmailSync(payload),
    onSuccess: (updated) => {
      queryClient.setQueryData(QUERY_KEY, updated);
      message.success('Đã lưu cấu hình hộp thư. Mật khẩu được mã hóa trước khi lưu.');
    },
  });

  const testMutation = useMutation({
    mutationFn: (payload: TestEmailSyncConnectionRequest) => adminApi.testEmailSync(payload),
    onMutate: () => setTestResult(null),
    onSuccess: (result) => setTestResult(result),
  });

  const deleteMutation = useMutation({
    mutationFn: () => adminApi.deleteEmailSync(),
    onSuccess: async () => {
      setTestResult(null);
      await queryClient.invalidateQueries({ queryKey: QUERY_KEY });
      message.success('Đã xóa cấu hình hộp thư và mật khẩu đã lưu.');
    },
  });

  const connectionFields = (values: EmailSyncFormValues): TestEmailSyncConnectionRequest => ({
    host: values.host.trim(),
    port: values.port,
    username: values.username.trim(),
    password: values.password ? values.password : null,
    folder: values.folder.trim() || 'INBOX',
  });

  const handleSave = (values: EmailSyncFormValues) => {
    saveMutation.mutate({
      ...connectionFields(values),
      syncFromDate: values.syncFromDate.format('YYYY-MM-DD'),
      intervalMinutes: values.intervalMinutes,
      isEnabled: values.isEnabled,
    });
  };

  const handleTest = async () => {
    const values = await form.validateFields(['host', 'port', 'username', 'password', 'folder']);
    testMutation.mutate(connectionFields(values as EmailSyncFormValues));
  };

  if (isLoading || !config) {
    return (
      <div style={{ textAlign: 'center', padding: 48 }}>
        <Spin />
      </div>
    );
  }

  return (
    <Space direction="vertical" size="large" style={{ width: '100%' }}>
      <Card
        title={
          <Space>
            <MailOutlined />
            <span>Đồng bộ hóa đơn từ email</span>
            {config.configured ? (
              config.isEnabled ? <Tag color="green">Đang bật</Tag> : <Tag>Đang tắt</Tag>
            ) : (
              <Tag>Chưa cấu hình</Tag>
            )}
          </Space>
        }
        extra={
          <Space>
            {config.updatedAt && (
              <Typography.Text type="secondary">Cập nhật lần cuối: {formatDateTimeVn(config.updatedAt)}</Typography.Text>
            )}
            {config.configured && <Link to="/email-sync">Xem lịch sử đồng bộ</Link>}
          </Space>
        }
      >
        <Space direction="vertical" size="middle" style={{ width: '100%' }}>
          {!config.credentialStoreReady && (
            <Alert
              type="warning"
              showIcon
              message="Chức năng đồng bộ email chưa sẵn sàng"
              description={`${CREDENTIAL_ISSUES[config.credentialStoreIssue ?? 'KEY_MISSING']} Các chức năng khác của hệ thống vẫn hoạt động bình thường. Quản trị viên máy chủ cần khai báo khóa rồi khởi động lại dịch vụ.`}
            />
          )}
          {config.passwordNeedsReentry && (
            <Alert
              type="error"
              showIcon
              message="Cần nhập lại mật khẩu hộp thư"
              description="Mật khẩu đã lưu không còn giải mã được, thường do khóa mã hóa trên máy chủ đã thay đổi. Vui lòng nhập lại mật khẩu rồi lưu."
            />
          )}
          <Alert
            type="info"
            showIcon
            message="Hộp thư được hỗ trợ"
            description={
              <ul style={{ margin: 0, paddingLeft: 20 }}>
                <li>
                  <b>Gmail:</b> máy chủ <Typography.Text code>imap.gmail.com</Typography.Text>, cổng 993. Tài khoản phải bật
                  xác minh 2 bước, sau đó tạo <b>Mật khẩu ứng dụng</b> (16 ký tự) và dán vào ô mật khẩu. Không dùng mật khẩu
                  đăng nhập Gmail.
                </li>
                <li>
                  <b>Mail doanh nghiệp:</b> dùng máy chủ IMAP, cổng TLS (thường là 993) và mật khẩu hộp thư do nhà cung cấp
                  mail cấp.
                </li>
                <li>
                  <b>Microsoft 365, Outlook.com, Hotmail:</b> chưa hỗ trợ vì Microsoft chỉ cho đăng nhập IMAP bằng OAuth2.
                </li>
              </ul>
            }
          />
        </Space>
      </Card>

      <Card title="Thông số hộp thư">
        <Form<EmailSyncFormValues> form={form} layout="vertical" onFinish={handleSave} disabled={!config.credentialStoreReady}>
          <Row gutter={16}>
            <Col xs={24} md={12}>
              <Form.Item
                label="Máy chủ IMAP"
                name="host"
                rules={[{ required: true, whitespace: true, message: 'Vui lòng nhập máy chủ IMAP' }]}
                extra={
                  <Button type="link" size="small" style={{ padding: 0 }} onClick={() => form.setFieldsValue({ host: 'imap.gmail.com', port: 993 })}>
                    Dùng thông số Gmail
                  </Button>
                }
              >
                <Input placeholder="VD: imap.gmail.com" autoComplete="off" />
              </Form.Item>
            </Col>
            <Col xs={24} md={4}>
              <Form.Item label="Cổng" name="port" rules={[{ required: true, message: 'Vui lòng nhập cổng' }]}>
                <InputNumber min={1} max={65535} style={{ width: '100%' }} />
              </Form.Item>
            </Col>
            <Col xs={24} md={8}>
              <Form.Item label="Thư mục" name="folder" extra="Mặc định INBOX.">
                <Input placeholder="INBOX" autoComplete="off" />
              </Form.Item>
            </Col>
          </Row>
          {isMicrosoft && (
            <Alert
              type="warning"
              showIcon
              style={{ marginBottom: 16 }}
              message="Máy chủ Microsoft không hỗ trợ đăng nhập IMAP bằng mật khẩu"
              description="Microsoft 365 và Outlook.com đã tắt đăng nhập IMAP bằng mật khẩu. Hệ thống chưa hỗ trợ OAuth2 nên kết nối sẽ bị từ chối."
            />
          )}
          <Row gutter={16}>
            <Col xs={24} md={12}>
              <Form.Item
                label="Tên đăng nhập (địa chỉ email)"
                name="username"
                rules={[{ required: true, whitespace: true, message: 'Vui lòng nhập tên đăng nhập' }]}
              >
                <Input placeholder="VD: hoadon@congty.vn" autoComplete="off" />
              </Form.Item>
            </Col>
            <Col xs={24} md={12}>
              <Form.Item
                label="Mật khẩu ứng dụng / mật khẩu IMAP"
                name="password"
                extra={
                  accountChanged
                    ? 'Bạn đã đổi máy chủ, cổng hoặc tên đăng nhập nên phải nhập lại mật khẩu.'
                    : keepsStoredPassword
                      ? 'Để trống để giữ mật khẩu đã lưu.'
                      : 'Mật khẩu được mã hóa trước khi lưu và không bao giờ hiển thị lại.'
                }
                rules={[{ max: 256, message: 'Mật khẩu không được vượt quá 256 ký tự' }]}
              >
                <Input.Password
                  placeholder={config.hasPassword ? '•••••••• (đã lưu)' : 'Nhập mật khẩu'}
                  autoComplete="new-password"
                />
              </Form.Item>
            </Col>
          </Row>
          <Row gutter={16}>
            <Col xs={24} md={8}>
              <Form.Item
                label="Lấy thư từ ngày"
                name="syncFromDate"
                rules={[{ required: true, message: 'Vui lòng chọn ngày' }]}
              >
                <DatePicker format="DD/MM/YYYY" style={{ width: '100%' }} disabledDate={(date) => date.isAfter(dayjs(), 'day')} />
              </Form.Item>
            </Col>
            <Col xs={24} md={8}>
              <Form.Item
                label="Chu kỳ đồng bộ (phút)"
                name="intervalMinutes"
                rules={[{ required: true, message: 'Vui lòng nhập chu kỳ' }]}
              >
                <InputNumber min={5} max={1440} style={{ width: '100%' }} />
              </Form.Item>
            </Col>
            <Col xs={24} md={8}>
              <Form.Item label="Đồng bộ tự động" name="isEnabled" valuePropName="checked">
                <Switch checkedChildren="Bật" unCheckedChildren="Tắt" />
              </Form.Item>
            </Col>
          </Row>

          {testResult && (
            <Alert
              style={{ marginBottom: 16 }}
              type={testResult.success ? 'success' : 'error'}
              showIcon
              message={testResult.success ? 'Kết nối thành công' : 'Kết nối thất bại'}
              description={
                testResult.success
                  ? `Đăng nhập được và mở được thư mục ở chế độ chỉ đọc (${testResult.messageCount ?? 0} thư).`
                  : testFailureText(testResult.errorCode)
              }
            />
          )}

          <Space wrap>
            <Button type="primary" htmlType="submit" icon={<SaveOutlined />} loading={saveMutation.isPending}>
              Lưu cấu hình
            </Button>
            <Button icon={<ApiOutlined />} onClick={handleTest} loading={testMutation.isPending}>
              Kiểm tra kết nối
            </Button>
            {config.configured && (
              <Popconfirm
                title="Xóa cấu hình hộp thư?"
                description="Mật khẩu đã lưu sẽ bị xóa. Hóa đơn đã nạp không bị ảnh hưởng."
                okText="Xóa"
                cancelText="Hủy"
                okButtonProps={{ danger: true }}
                onConfirm={() => deleteMutation.mutate()}
              >
                <Button danger icon={<DeleteOutlined />} loading={deleteMutation.isPending}>
                  Xóa cấu hình
                </Button>
              </Popconfirm>
            )}
          </Space>
        </Form>
      </Card>
    </Space>
  );
}
