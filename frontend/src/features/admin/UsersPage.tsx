import { useMemo, useState } from 'react';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  DeleteOutlined,
  EditOutlined,
  LockOutlined,
  PlusOutlined,
  TeamOutlined,
  UnlockOutlined,
} from '@ant-design/icons';
import { Alert, Button, Card, Form, Input, Modal, Select, Space, Table, Tag, Tooltip, Typography, message } from 'antd';
import type { ColumnsType } from 'antd/es/table';
import { adminApi } from '../../api/endpoints/admin';
import { ActionImpact, DangerModalTitle } from '../../components/ActionImpact';
import { ROLE_LABELS, RoleBadge } from '../../components/StatusBadge';
import { TableToolbar, filteredEmptyText } from '../../components/TableToolbar';
import { useAuth } from '../../context/AuthContext';
import { useConfirmDialogs } from '../../hooks/useConfirmDialogs';
import type { CreateUserRequest, UpdateUserRequest, UserDto, UserRole } from '../../types';
import { formatDateTimeVn } from '../../utils/format';
import { matchesOption, matchesSearch } from '../../utils/tableSearch';

type ActiveFilter = 'ACTIVE' | 'LOCKED';

interface DeleteUserFormValues {
  reason: string;
}

interface EditUserFormValues {
  fullName: string;
  role: UserRole;
  password?: string;
}

const roleOptions: { value: UserRole; label: string }[] = [
  { value: 'ADMIN', label: ROLE_LABELS.ADMIN },
  { value: 'ACCOUNTANT', label: ROLE_LABELS.ACCOUNTANT },
  { value: 'OWNER', label: ROLE_LABELS.OWNER },
];

const statusOptions: { value: ActiveFilter; label: string }[] = [
  { value: 'ACTIVE', label: 'Đang hoạt động' },
  { value: 'LOCKED', label: 'Đã khóa' },
];

function describeUser(user: UserDto): string {
  return `${user.fullName} (${user.email})`;
}

export function UsersPage() {
  const { user: currentUser } = useAuth();
  const queryClient = useQueryClient();
  const { confirmDanger, confirmSafe } = useConfirmDialogs();

  const [createOpen, setCreateOpen] = useState(false);
  const [editTarget, setEditTarget] = useState<UserDto | null>(null);
  const [deleteTarget, setDeleteTarget] = useState<UserDto | null>(null);
  const [search, setSearch] = useState('');
  const [roleFilter, setRoleFilter] = useState<UserRole | undefined>(undefined);
  const [statusFilter, setStatusFilter] = useState<ActiveFilter | undefined>(undefined);
  const [createForm] = Form.useForm<CreateUserRequest>();
  const [editForm] = Form.useForm<EditUserFormValues>();
  const [deleteForm] = Form.useForm<DeleteUserFormValues>();

  const { data: users, isLoading } = useQuery({
    queryKey: ['admin-users'],
    queryFn: () => adminApi.listUsers(),
  });

  const refreshUsers = () => queryClient.invalidateQueries({ queryKey: ['admin-users'] });

  const createMutation = useMutation({
    mutationFn: (payload: CreateUserRequest) => adminApi.createUser(payload),
    onSuccess: () => {
      message.success('Đã tạo tài khoản người dùng mới.');
      setCreateOpen(false);
      createForm.resetFields();
      void refreshUsers();
    },
  });

  const updateMutation = useMutation({
    mutationFn: ({ id, payload }: { id: string; payload: UpdateUserRequest }) => adminApi.updateUser(id, payload),
    onSuccess: () => {
      message.success('Đã lưu thông tin người dùng.');
      setEditTarget(null);
      editForm.resetFields();
      void refreshUsers();
    },
  });

  const deleteMutation = useMutation({
    mutationFn: ({ id, reason }: { id: string; reason: string }) => adminApi.deleteUser(id, { reason }),
    onSuccess: () => {
      message.success('Đã xóa tài khoản và đăng xuất người dùng khỏi mọi phiên làm việc.');
      setDeleteTarget(null);
      deleteForm.resetFields();
      void refreshUsers();
    },
  });

  const filteredUsers = useMemo(
    () =>
      (users ?? []).filter(
        (u) =>
          matchesSearch(search, u.fullName, u.email) &&
          matchesOption(roleFilter, u.role) &&
          matchesOption(statusFilter, u.isActive ? 'ACTIVE' : 'LOCKED'),
      ),
    [users, search, roleFilter, statusFilter],
  );

  const hasActiveFilters = roleFilter !== undefined || statusFilter !== undefined;
  const isFiltering = hasActiveFilters || search.trim().length > 0;

  const resetFilters = () => {
    setSearch('');
    setRoleFilter(undefined);
    setStatusFilter(undefined);
  };

  const handleLock = (record: UserDto) => {
    confirmDanger({
      title: 'Khóa tài khoản người dùng',
      target: describeUser(record),
      consequences: [
        'Người dùng bị đăng xuất ngay lập tức khỏi mọi thiết bị đang đăng nhập.',
        'Người dùng không thể đăng nhập lại cho tới khi được mở khóa.',
        'Dữ liệu, hóa đơn và nhật ký thao tác của người dùng vẫn được giữ nguyên.',
      ],
      okText: 'Khóa tài khoản',
      onConfirm: async () => {
        await adminApi.updateUser(record.id, { isActive: false });
        message.success(`Đã khóa tài khoản ${record.email}.`);
        await refreshUsers();
      },
    });
  };

  const handleUnlock = (record: UserDto) => {
    confirmSafe({
      title: 'Mở khóa tài khoản người dùng',
      target: describeUser(record),
      consequences: [
        'Người dùng có thể đăng nhập lại bằng mật khẩu hiện tại.',
        'Các phiên đăng nhập cũ đã bị thu hồi khi khóa vẫn không dùng lại được.',
      ],
      okText: 'Mở khóa',
      onConfirm: async () => {
        await adminApi.updateUser(record.id, { isActive: true });
        message.success(`Đã mở khóa tài khoản ${record.email}.`);
        await refreshUsers();
      },
    });
  };

  const handleOpenEdit = (record: UserDto) => {
    setEditTarget(record);
    editForm.setFieldsValue({ fullName: record.fullName, role: record.role, password: '' });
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
        password: values.password?.trim() ? values.password : null,
      },
    });
  };

  const handleDeleteSubmit = async () => {
    if (!deleteTarget) {
      return;
    }
    const values = await deleteForm.validateFields();
    deleteMutation.mutate({ id: deleteTarget.id, reason: values.reason.trim() });
  };

  const columns: ColumnsType<UserDto> = [
    {
      title: 'Họ và tên',
      dataIndex: 'fullName',
      key: 'fullName',
      sorter: (a, b) => a.fullName.localeCompare(b.fullName, 'vi'),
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
      sorter: (a, b) => a.createdAt.localeCompare(b.createdAt),
      render: (ts: string) => formatDateTimeVn(ts),
    },
    {
      title: 'Thao tác',
      key: 'actions',
      width: 280,
      render: (_, record) => {
        const isSelf = record.id === currentUser?.id;
        const selfHint = isSelf ? 'Bạn không thể thực hiện thao tác này với chính tài khoản của mình.' : undefined;
        return (
          <Space size={0} wrap>
            <Button type="link" size="small" icon={<EditOutlined />} onClick={() => handleOpenEdit(record)}>
              Chỉnh sửa
            </Button>
            {record.isActive ? (
              <Tooltip title={selfHint}>
                <Button
                  type="link"
                  size="small"
                  danger
                  icon={<LockOutlined />}
                  disabled={isSelf}
                  onClick={() => handleLock(record)}
                >
                  Khóa
                </Button>
              </Tooltip>
            ) : (
              <Button type="link" size="small" icon={<UnlockOutlined />} onClick={() => handleUnlock(record)}>
                Mở khóa
              </Button>
            )}
            <Tooltip title={selfHint}>
              <Button
                type="link"
                size="small"
                danger
                icon={<DeleteOutlined />}
                disabled={isSelf}
                onClick={() => setDeleteTarget(record)}
              >
                Xóa
              </Button>
            </Tooltip>
          </Space>
        );
      },
    },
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
      <TableToolbar
        searchValue={search}
        onSearchChange={setSearch}
        searchPlaceholder="Tìm theo họ tên hoặc email"
        hasActiveFilters={hasActiveFilters}
        onReset={resetFilters}
        shownCount={filteredUsers.length}
        totalCount={users?.length ?? 0}
        filters={
          <>
            <Select<UserRole>
              allowClear
              placeholder="Tất cả vai trò"
              options={roleOptions}
              value={roleFilter}
              onChange={setRoleFilter}
              style={{ width: 210 }}
            />
            <Select<ActiveFilter>
              allowClear
              placeholder="Tất cả trạng thái"
              options={statusOptions}
              value={statusFilter}
              onChange={setStatusFilter}
              style={{ width: 180 }}
            />
          </>
        }
      />

      <Table<UserDto>
        rowKey="id"
        loading={isLoading}
        columns={columns}
        dataSource={filteredUsers}
        locale={{ emptyText: filteredEmptyText(isFiltering, 'Chưa có người dùng nào.') }}
        pagination={{ pageSize: 10, showSizeChanger: true, showTotal: (total) => `Tổng ${total} người dùng` }}
        scroll={{ x: 900 }}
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
          <Form.Item label="Họ và tên" name="fullName" rules={[{ required: true, message: 'Vui lòng nhập họ tên' }]}>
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
            <Input placeholder="ketoan@congty.vn" />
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
          <Form.Item label="Vai trò" name="role" rules={[{ required: true, message: 'Vui lòng chọn vai trò' }]}>
            <Select options={roleOptions} />
          </Form.Item>
        </Form>
      </Modal>

      <Modal
        title={`Chỉnh sửa tài khoản: ${editTarget?.email ?? ''}`}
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
          message="Khi đổi vai trò hoặc đặt lại mật khẩu, người dùng sẽ được yêu cầu đăng nhập lại trên mọi thiết bị."
        />
        <Form<EditUserFormValues> form={editForm} layout="vertical">
          <Form.Item label="Họ và tên" name="fullName" rules={[{ required: true, message: 'Vui lòng nhập họ tên' }]}>
            <Input />
          </Form.Item>
          <Form.Item
            label="Vai trò"
            name="role"
            rules={[{ required: true, message: 'Vui lòng chọn vai trò' }]}
            extra={editTarget?.id === currentUser?.id ? 'Bạn không thể tự thay đổi vai trò của chính mình.' : undefined}
          >
            <Select options={roleOptions} disabled={editTarget?.id === currentUser?.id} />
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
        title={<DangerModalTitle>Xóa tài khoản người dùng</DangerModalTitle>}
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
        {deleteTarget && (
          <ActionImpact
            tone="danger"
            target={describeUser(deleteTarget)}
            consequences={[
              'Tài khoản bị vô hiệu hóa và không còn hiển thị trong danh sách người dùng.',
              'Người dùng bị đăng xuất ngay lập tức khỏi mọi thiết bị.',
              'Dữ liệu và nhật ký thao tác của người dùng vẫn được lưu giữ để tra soát.',
            ]}
          />
        )}
        <Form<DeleteUserFormValues> form={deleteForm} layout="vertical" style={{ marginTop: 16 }}>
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
