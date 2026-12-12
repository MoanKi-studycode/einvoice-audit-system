import { useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { DeleteOutlined, EditOutlined, PlusOutlined, TeamOutlined } from '@ant-design/icons';
import {
  Alert,
  Button,
  Card,
  Form,
  Input,
  Modal,
  Select,
  Space,
  Switch,
  Table,
  Tag,
  Typography,
  message,
} from 'antd';
import type { ColumnsType } from 'antd/es/table';
import { adminApi } from '../../api/endpoints/admin';
import { RoleBadge } from '../../components/StatusBadge';
import { useAuth } from '../../context/AuthContext';
import type { CreateUserRequest, UpdateUserRequest, UserDto, UserRole } from '../../types';
import { formatDateTimeVn } from '../../utils/format';

interface DeleteUserFormValues {
  reason: string;
}

interface EditUserFormValues {
  fullName: string;
  role: UserRole;
  isActive: boolean;
  password?: string;
}

export function UsersPage() {
  const { user: currentUser } = useAuth();
  const queryClient = useQueryClient();

  const [createOpen, setCreateOpen] = useState(false);
  const [editTarget, setEditTarget] = useState<UserDto | null>(null);
  const [createForm] = Form.useForm<CreateUserRequest>();
  const [editForm] = Form.useForm<EditUserFormValues>();
  const [deleteTarget, setDeleteTarget] = useState<UserDto | null>(null);
  const [deleteForm] = Form.useForm<DeleteUserFormValues>();

  const { data: users, isLoading } = useQuery({
    queryKey: ['admin-users'],
    queryFn: () => adminApi.listUsers(),
  });

  const createMutation = useMutation({
    mutationFn: (payload: CreateUserRequest) => adminApi.createUser(payload),
    onSuccess: () => {
      message.success('Đã tạo tài khoản người dùng mới.');
      setCreateOpen(false);
      createForm.resetFields();
      void queryClient.invalidateQueries({ queryKey: ['admin-users'] });
    },
  });

  const updateMutation = useMutation({
    mutationFn: ({ id, payload }: { id: string; payload: UpdateUserRequest }) =>
      adminApi.updateUser(id, payload),
    onSuccess: () => {
      message.success('Đã cập nhật thông tin người dùng.');
      setEditTarget(null);
      editForm.resetFields();
      void queryClient.invalidateQueries({ queryKey: ['admin-users'] });
    },
  });

  const deleteMutation = useMutation({
    mutationFn: ({ id, reason }: { id: string; reason: string }) => adminApi.deleteUser(id, { reason }),
    onSuccess: () => {
      message.success('Đã xóa tài khoản và đăng xuất người dùng khỏi mọi phiên làm việc.');
      setDeleteTarget(null);
      deleteForm.resetFields();
      void queryClient.invalidateQueries({ queryKey: ['admin-users'] });
    },
  });

  const handleDeleteSubmit = async () => {
    if (!deleteTarget) {
      return;
    }
    const values = await deleteForm.validateFields();
    deleteMutation.mutate({ id: deleteTarget.id, reason: values.reason.trim() });
  };

  const handleOpenEdit = (record: UserDto) => {
    setEditTarget(record);
    editForm.setFieldsValue({
      fullName: record.fullName,
      role: record.role,
      isActive: record.isActive,
      password: '',
    });
  };

  const handleCreateSubmit = async () => {
    const values = await createForm.validateFields();
    createMutation.mutate({
      email: values.email.trim(),
      password: values.password,
      fullName: values.fullName.trim(),
      role: values.role,
    });
  };

  const handleEditSubmit = async () => {
    if (!editTarget) {
      return;
    }
    const values = await editForm.validateFields();
    updateMutation.mutate({
      id: editTarget.id,
      payload: {
        fullName: values.fullName.trim(),
        role: values.role,
        isActive: values.isActive,
        password: values.password?.trim() ? values.password : null,
      },
    });
  };

  const columns: ColumnsType<UserDto> = [
    {
      title: 'Họ và tên',
      dataIndex: 'fullName',
      key: 'fullName',
      render: (name: string, record) => (
        <Space>
          <Typography.Text strong>{name}</Typography.Text>
          {record.id === currentUser?.id && <Tag color="blue">Bạn</Tag>}
        </Space>
      ),
    },
    { title: 'Email', dataIndex: 'email', key: 'email' },
    {
      title: 'Vai trò',
      dataIndex: 'role',
      key: 'role',
      render: (role: UserRole) => <RoleBadge role={role} />,
    },
    {
      title: 'Trạng thái',
      dataIndex: 'isActive',
      key: 'isActive',
      render: (active: boolean) =>
        active ? <Tag color="success">Đang hoạt động</Tag> : <Tag color="default">Đã khóa</Tag>,
    },
    {
      title: 'Ngày tạo',
      dataIndex: 'createdAt',
      key: 'createdAt',
      render: (ts: string) => formatDateTimeVn(ts),
    },
    {
      title: 'Thao tác',
      key: 'actions',
      width: 200,
      render: (_, record) => (
        <Space size={0}>
          <Button type="link" size="small" icon={<EditOutlined />} onClick={() => handleOpenEdit(record)}>
            Chỉnh sửa
          </Button>
          <Button
            type="link"
            size="small"
            danger
            icon={<DeleteOutlined />}
            disabled={record.id === currentUser?.id}
            onClick={() => setDeleteTarget(record)}
          >
            Xóa
          </Button>
        </Space>
      ),
    },
  ];

  const roleOptions: { value: UserRole; label: string }[] = [
    { value: 'ADMIN', label: 'Quản trị viên' },
    { value: 'ACCOUNTANT', label: 'Kế toán' },
    { value: 'OWNER', label: 'Chủ doanh nghiệp (Chỉ xem)' },
  ];

  return (
    <Card
      title={
        <Space>
          <TeamOutlined />
          <span>Quản lý Người dùng &amp; Phân quyền</span>
        </Space>
      }
      extra={
        <Button type="primary" icon={<PlusOutlined />} onClick={() => setCreateOpen(true)}>
          Thêm người dùng
        </Button>
      }
    >
      <Table<UserDto>
        rowKey="id"
        loading={isLoading}
        columns={columns}
        dataSource={users ?? []}
        pagination={false}
        scroll={{ x: 750 }}
      />

      <Modal
        title="Tạo tài khoản người dùng mới"
        open={createOpen}
        okText="Tạo tài khoản"
        cancelText="Hủy"
        confirmLoading={createMutation.isPending}
        onOk={() => void handleCreateSubmit()}
        onCancel={() => {
          setCreateOpen(false);
          createForm.resetFields();
        }}
      >
        <Form<CreateUserRequest> form={createForm} layout="vertical" initialValues={{ role: 'ACCOUNTANT' }}>
          <Form.Item
            label="Họ và tên"
            name="fullName"
            rules={[{ required: true, message: 'Vui lòng nhập họ tên' }]}
          >
            <Input placeholder="Nguyễn Văn A" />
          </Form.Item>
          <Form.Item
            label="Email"
            name="email"
            rules={[
              { required: true, message: 'Vui lòng nhập email' },
              { type: 'email', message: 'Email không hợp lệ' },
            ]}
          >
            <Input placeholder="ketoan@company.vn" />
          </Form.Item>
          <Form.Item
            label="Mật khẩu khởi tạo"
            name="password"
            rules={[
              { required: true, message: 'Vui lòng nhập mật khẩu' },
              { min: 8, message: 'Mật khẩu tối thiểu 8 ký tự' },
            ]}
          >
            <Input.Password placeholder="Tối thiểu 8 ký tự" />
          </Form.Item>
          <Form.Item label="Vai trò" name="role" rules={[{ required: true, message: 'Chọn vai trò' }]}>
            <Select options={roleOptions} />
          </Form.Item>
        </Form>
      </Modal>

      <Modal
        title={`Cập nhật tài khoản: ${editTarget?.email ?? ''}`}
        open={editTarget !== null}
        okText="Lưu thay đổi"
        cancelText="Hủy"
        confirmLoading={updateMutation.isPending}
        onOk={() => void handleEditSubmit()}
        onCancel={() => {
          setEditTarget(null);
          editForm.resetFields();
        }}
      >
        <Alert
          type="info"
          showIcon
          style={{ marginBottom: 16 }}
          message="Khi khóa tài khoản, đổi vai trò hoặc đặt lại mật khẩu, người dùng sẽ bị đăng xuất ngay khỏi mọi thiết bị."
        />
        <Form<EditUserFormValues> form={editForm} layout="vertical">
          <Form.Item
            label="Họ và tên"
            name="fullName"
            rules={[{ required: true, message: 'Vui lòng nhập họ tên' }]}
          >
            <Input />
          </Form.Item>
          <Form.Item label="Vai trò" name="role" rules={[{ required: true }]}>
            <Select options={roleOptions} disabled={editTarget?.id === currentUser?.id} />
          </Form.Item>
          <Form.Item label="Trạng thái kích hoạt" name="isActive" valuePropName="checked">
            <Switch
              checkedChildren="Hoạt động"
              unCheckedChildren="Khóa"
              disabled={editTarget?.id === currentUser?.id}
            />
          </Form.Item>
          <Form.Item
            label="Đặt lại mật khẩu mới (để trống nếu không đổi)"
            name="password"
            rules={[{ min: 8, message: 'Mật khẩu tối thiểu 8 ký tự' }]}
          >
            <Input.Password placeholder="Để trống nếu giữ nguyên mật khẩu hiện tại" />
          </Form.Item>
        </Form>
      </Modal>

      <Modal
        title={`Xóa tài khoản: ${deleteTarget?.email ?? ''}`}
        open={deleteTarget !== null}
        okText="Xóa tài khoản"
        okButtonProps={{ danger: true }}
        cancelText="Hủy"
        confirmLoading={deleteMutation.isPending}
        onOk={() => void handleDeleteSubmit()}
        onCancel={() => {
          setDeleteTarget(null);
          deleteForm.resetFields();
        }}
      >
        <Alert
          type="warning"
          showIcon
          style={{ marginBottom: 16 }}
          message="Tài khoản sẽ bị vô hiệu hóa và đăng xuất ngay khỏi mọi phiên làm việc. Dữ liệu và nhật ký thao tác của người dùng vẫn được lưu giữ."
        />
        <Form<DeleteUserFormValues> form={deleteForm} layout="vertical">
          <Form.Item
            label="Lý do xóa"
            name="reason"
            rules={[
              { required: true, whitespace: true, message: 'Vui lòng nhập lý do xóa tài khoản' },
              { max: 500, message: 'Lý do tối đa 500 ký tự' },
            ]}
          >
            <Input.TextArea rows={3} placeholder="Ví dụ: Nhân viên nghỉ việc" />
          </Form.Item>
        </Form>
      </Modal>
    </Card>
  );
}
