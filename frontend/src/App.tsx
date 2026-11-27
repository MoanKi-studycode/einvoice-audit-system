import { SafetyCertificateOutlined } from '@ant-design/icons';
import { Card, Layout, Space, Tag, Typography } from 'antd';

const { Header, Content } = Layout;
const { Title, Paragraph } = Typography;

export function App() {
  return (
    <Layout style={{ minHeight: '100vh' }}>
      <Header style={{ display: 'flex', alignItems: 'center', gap: 12 }}>
        <SafetyCertificateOutlined style={{ color: '#fff', fontSize: 22 }} />
        <Title level={4} style={{ color: '#fff', margin: 0 }}>
          E-Invoice Audit & Reconciliation Portal
        </Title>
      </Header>
      <Content style={{ padding: 24, display: 'flex', justifyContent: 'center', alignItems: 'center' }}>
        <Card style={{ maxWidth: 640, width: '100%' }}>
          <Space direction="vertical" size="middle" style={{ width: '100%' }}>
            <Tag color="blue">Phase 1 MVP — Bootstrap Ready</Tag>
            <Title level={3} style={{ margin: 0 }}>
              Hệ thống Kiểm tra, Đối chiếu & Lưu trữ Hóa đơn Điện tử
            </Title>
            <Paragraph type="secondary" style={{ margin: 0 }}>
              Workspace Frontend (React 18 + TypeScript strict + Vite + Ant Design v5 + TanStack Query + Recharts) đã
              sẵn sàng cho các phase triển khai tiếp theo.
            </Paragraph>
          </Space>
        </Card>
      </Content>
    </Layout>
  );
}

export default App;
