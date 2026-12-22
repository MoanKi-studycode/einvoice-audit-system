import { Suspense, useMemo, useState } from 'react';
import { Outlet, useLocation, useNavigate } from 'react-router-dom';
import {
  AuditOutlined,
  BarChartOutlined,
  CalculatorOutlined,
  CloudUploadOutlined,
  FileTextOutlined,
  HistoryOutlined,
  InboxOutlined,
  LogoutOutlined,
  MailOutlined,
  RadarChartOutlined,
  SafetyCertificateOutlined,
  SettingOutlined,
  TeamOutlined,
  UserOutlined,
} from '@ant-design/icons';
import { Avatar, Button, Dropdown, Layout, Menu, Space, Typography } from 'antd';
import type { MenuProps } from 'antd';
import { useAuth } from '../context/AuthContext';
import { PageLoading } from './PageLoading';
import { RoleBadge } from './StatusBadge';

const { Header, Sider, Content } = Layout;

export function AppLayout() {
  const [collapsed, setCollapsed] = useState(false);
  const { user, canWrite, isAdmin, logout } = useAuth();
  const location = useLocation();
  const navigate = useNavigate();

  const menuItems = useMemo<MenuProps['items']>(() => {
    const items: MenuProps['items'] = [
      {
        key: '/reports',
        icon: <BarChartOutlined />,
        label: 'Tổng quan & Báo cáo',
      },
      {
        key: '/risk-radar',
        icon: <RadarChartOutlined />,
        label: 'Radar rủi ro thuế',
      },
      {
        key: '/vat-estimate',
        icon: <CalculatorOutlined />,
        label: 'Ước tính khấu trừ GTGT',
      },
      {
        key: '/invoices',
        icon: <FileTextOutlined />,
        label: 'Danh sách hóa đơn',
      },
    ];

    if (canWrite) {
      items.push({
        key: '/upload',
        icon: <CloudUploadOutlined />,
        label: 'Tải lên hóa đơn',
      });
      items.push({
        key: '/email-sync',
        icon: <InboxOutlined />,
        label: 'Hóa đơn từ email',
      });
    }

    items.push({
      key: '/reconciliation',
      icon: <AuditOutlined />,
      label: canWrite ? 'Đối chiếu CQT' : 'Kết quả đối chiếu CQT',
    });

    if (isAdmin) {
      items.push({
        key: 'admin-group',
        icon: <SettingOutlined />,
        label: 'Quản trị hệ thống',
        children: [
          {
            key: '/admin/company',
            icon: <SettingOutlined />,
            label: 'Thông tin doanh nghiệp',
          },
          {
            key: '/admin/users',
            icon: <TeamOutlined />,
            label: 'Người dùng & Phân quyền',
          },
          {
            key: '/admin/email-sync',
            icon: <MailOutlined />,
            label: 'Đồng bộ email',
          },
          {
            key: '/admin/audit-logs',
            icon: <HistoryOutlined />,
            label: 'Nhật ký hệ thống',
          },
        ],
      });
    }

    return items;
  }, [canWrite, isAdmin]);

  const selectedKey = useMemo(() => {
    const path = location.pathname;
    if (path.startsWith('/risk-radar')) {
      return '/risk-radar';
    }
    if (path.startsWith('/vat-estimate')) {
      return '/vat-estimate';
    }
    if (path.startsWith('/invoices')) {
      return '/invoices';
    }
    if (path.startsWith('/upload')) {
      return '/upload';
    }
    if (path.startsWith('/email-sync')) {
      return '/email-sync';
    }
    if (path.startsWith('/reconciliation')) {
      return '/reconciliation';
    }
    if (path.startsWith('/admin/company')) {
      return '/admin/company';
    }
    if (path.startsWith('/admin/users')) {
      return '/admin/users';
    }
    if (path.startsWith('/admin/email-sync')) {
      return '/admin/email-sync';
    }
    if (path.startsWith('/admin/audit-logs')) {
      return '/admin/audit-logs';
    }
    return '/reports';
  }, [location.pathname]);

  const handleLogout = async () => {
    await logout();
    navigate('/login', { replace: true });
  };

  const userDropdownItems: MenuProps['items'] = [
    {
      key: 'user-info',
      label: (
        <div>
          <Typography.Text strong>{user?.fullName}</Typography.Text>
          <br />
          <Typography.Text type="secondary" style={{ fontSize: 12 }}>
            {user?.email}
          </Typography.Text>
        </div>
      ),
      disabled: true,
    },
    { type: 'divider' },
    {
      key: 'logout',
      icon: <LogoutOutlined />,
      label: 'Đăng xuất',
      onClick: () => {
        void handleLogout();
      },
    },
  ];

  return (
    <Layout style={{ minHeight: '100vh' }}>
      <Sider
        collapsible
        collapsed={collapsed}
        onCollapse={setCollapsed}
        width={250}
        theme="dark"
      >
        <div
          style={{
            height: 64,
            display: 'flex',
            alignItems: 'center',
            justifyContent: collapsed ? 'center' : 'flex-start',
            padding: collapsed ? '0 8px' : '0 20px',
            gap: 10,
            borderBottom: '1px solid rgba(255,255,255,0.1)',
          }}
        >
          <SafetyCertificateOutlined style={{ color: '#4096ff', fontSize: 24, flexShrink: 0 }} />
          {!collapsed && (
            <Typography.Text strong style={{ color: '#fff', fontSize: 15, whiteSpace: 'nowrap' }}>
              Quản lý HĐĐT
            </Typography.Text>
          )}
        </div>

        <Menu
          theme="dark"
          mode="inline"
          selectedKeys={[selectedKey]}
          defaultOpenKeys={isAdmin ? ['admin-group'] : []}
          items={menuItems}
          onClick={({ key }) => {
            if (key.startsWith('/')) {
              navigate(key);
            }
          }}
        />
      </Sider>

      <Layout>
        <Header
          style={{
            background: '#fff',
            padding: '0 24px',
            display: 'flex',
            alignItems: 'center',
            justifyContent: 'space-between',
            borderBottom: '1px solid #f0f0f0',
          }}
        >
          <Typography.Text strong style={{ fontSize: 16 }}>
            Hệ thống Kiểm tra, Đối chiếu &amp; Lưu trữ Hóa đơn Điện tử
          </Typography.Text>

          {user && (
            <Space size="middle">
              <RoleBadge role={user.role} />
              <Dropdown menu={{ items: userDropdownItems }} placement="bottomRight">
                <Button type="text" style={{ height: 'auto', padding: '4px 8px' }}>
                  <Space>
                    <Avatar size="small" icon={<UserOutlined />} style={{ backgroundColor: '#1677ff' }} />
                    <Typography.Text>{user.fullName}</Typography.Text>
                  </Space>
                </Button>
              </Dropdown>
            </Space>
          )}
        </Header>

        <Content style={{ margin: 24, minHeight: 280 }}>
          <Suspense fallback={<PageLoading />}>
            <Outlet />
          </Suspense>
        </Content>
      </Layout>
    </Layout>
  );
}
