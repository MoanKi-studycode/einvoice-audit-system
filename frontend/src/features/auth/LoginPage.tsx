import { useEffect, useState } from 'react';
import { useLocation, useNavigate } from 'react-router-dom';
import { LockOutlined, MailOutlined, SafetyCertificateOutlined } from '@ant-design/icons';
import { Alert, Button, Card, Form, Input, Space, Typography } from 'antd';
import { useAuth } from '../../context/AuthContext';
import type { LoginRequest } from '../../types';
import { consumeSessionEndMessage, describeLoginFailure } from '../../utils/authMessages';

interface LocationState {
  from?: string;
}

export function LoginPage() {
  const { login } = useAuth();
  const navigate = useNavigate();
  const location = useLocation();
  const [submitting, setSubmitting] = useState(false);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [sessionEndMessage] = useState<string | null>(() => consumeSessionEndMessage());
  const [retryAt, setRetryAt] = useState<Date | null>(null);

  useEffect(() => {
    if (!retryAt) {
      return undefined;
    }
    const remaining = retryAt.getTime() - Date.now();
    if (remaining <= 0) {
      setRetryAt(null);
      return undefined;
    }
    const timer = window.setTimeout(() => setRetryAt(null), remaining);
    return () => window.clearTimeout(timer);
  }, [retryAt]);

  const from = (location.state as LocationState | null)?.from || '/reports';

  const onFinish = async (values: LoginRequest) => {
    setErrorMessage(null);
    setSubmitting(true);
    try {
      await login(values);
      navigate(from, { replace: true });
    } catch (error) {
      const failure = describeLoginFailure(error);
      setErrorMessage(failure.message);
      setRetryAt(failure.retryAt);
    } finally {
      setSubmitting(false);
    }
  };

  return (
    <div
      style={{
        minHeight: '100vh',
        display: 'flex',
        alignItems: 'center',
        justifyContent: 'center',
        background: 'linear-gradient(135deg, #001529 0%, #0958d9 100%)',
        padding: 16,
      }}
    >
      <Card style={{ width: '100%', maxWidth: 420, boxShadow: '0 8px 28px rgba(0, 0, 0, 0.25)' }}>
        <Space direction="vertical" size="large" style={{ width: '100%' }}>
          <div style={{ textAlign: 'center' }}>
            <SafetyCertificateOutlined style={{ fontSize: 40, color: '#1677ff', marginBottom: 8 }} />
            <Typography.Title level={3} style={{ margin: 0 }}>
              Quản lý Hóa đơn Điện tử
            </Typography.Title>
            <Typography.Text type="secondary">
              Hệ thống Kiểm tra, Đối chiếu &amp; Lưu trữ Hóa đơn Điện tử
            </Typography.Text>
          </div>

          {sessionEndMessage && !errorMessage && <Alert type="warning" showIcon message={sessionEndMessage} />}
          {errorMessage && (
            <Alert type={retryAt ? 'warning' : 'error'} showIcon message={errorMessage} />
          )}

          <Form<LoginRequest> layout="vertical" onFinish={onFinish} autoComplete="on" size="large">
            <Form.Item
              label="Email đăng nhập"
              name="email"
              rules={[
                { required: true, message: 'Vui lòng nhập email' },
                { type: 'email', message: 'Định dạng email không hợp lệ' },
              ]}
            >
              <Input prefix={<MailOutlined />} placeholder="admin@local.test" autoComplete="username" />
            </Form.Item>

            <Form.Item
              label="Mật khẩu"
              name="password"
              rules={[{ required: true, message: 'Vui lòng nhập mật khẩu' }]}
            >
              <Input.Password
                prefix={<LockOutlined />}
                placeholder="Nhập mật khẩu"
                autoComplete="current-password"
              />
            </Form.Item>

            <Form.Item style={{ marginBottom: 0 }}>
              <Button type="primary" htmlType="submit" loading={submitting} disabled={retryAt !== null} block>
                {retryAt ? 'Tạm khóa đăng nhập' : 'Đăng nhập'}
              </Button>
            </Form.Item>
          </Form>
        </Space>
      </Card>
    </div>
  );
}
