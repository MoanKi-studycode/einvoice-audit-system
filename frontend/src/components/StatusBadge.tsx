import {
  CheckCircleOutlined,
  ClockCircleOutlined,
  CloseCircleOutlined,
  ExclamationCircleOutlined,
  FileSearchOutlined,
  QuestionCircleOutlined,
} from '@ant-design/icons';
import { Tag } from 'antd';
import type {
  AuditCheckCode,
  AuditCheckStatus,
  AuditStatus,
  InvoiceDirection,
  LifecycleStatus,
  UserRole,
} from '../types';

export function AuditStatusBadge({ status }: { status: AuditStatus }) {
  switch (status) {
    case 'VERIFIED':
      return (
        <Tag color="success" icon={<CheckCircleOutlined />}>
          Đã xác thực
        </Tag>
      );
    case 'PENDING_XML':
      return (
        <Tag color="processing" icon={<ClockCircleOutlined />}>
          Chờ XML gốc
        </Tag>
      );
    case 'WARNING':
      return (
        <Tag color="warning" icon={<ExclamationCircleOutlined />}>
          Cảnh báo
        </Tag>
      );
    case 'INVALID':
      return (
        <Tag color="error" icon={<CloseCircleOutlined />}>
          Không hợp lệ
        </Tag>
      );
    case 'MANUAL_REVIEW':
      return (
        <Tag color="purple" icon={<FileSearchOutlined />}>
          Cần nhập thủ công
        </Tag>
      );
  }
}

export function AuditCheckStatusBadge({ status }: { status: AuditCheckStatus }) {
  switch (status) {
    case 'PASS':
      return (
        <Tag color="success" icon={<CheckCircleOutlined />}>
          Đạt
        </Tag>
      );
    case 'WARNING':
      return (
        <Tag color="warning" icon={<ExclamationCircleOutlined />}>
          Cảnh báo
        </Tag>
      );
    case 'FAIL':
      return (
        <Tag color="error" icon={<CloseCircleOutlined />}>
          Không đạt
        </Tag>
      );
    case 'UNVERIFIED_EXTERNAL':
      return (
        <Tag color="orange" icon={<QuestionCircleOutlined />}>
          Chưa xác minh ngoài
        </Tag>
      );
  }
}

export function LifecycleStatusBadge({ status }: { status: LifecycleStatus }) {
  switch (status) {
    case 'ORIGINAL':
      return <Tag color="blue">Hóa đơn gốc</Tag>;
    case 'REPLACED':
      return <Tag color="default">Đã bị thay thế</Tag>;
    case 'ADJUSTED':
      return <Tag color="cyan">Đã điều chỉnh</Tag>;
    case 'CANCELLED':
      return <Tag color="red">Đã hủy</Tag>;
  }
}

export function DirectionBadge({ direction }: { direction: InvoiceDirection }) {
  return direction === 'INPUT' ? <Tag color="geekblue">Đầu vào</Tag> : <Tag color="green">Đầu ra</Tag>;
}

export function RoleBadge({ role }: { role: UserRole }) {
  switch (role) {
    case 'ADMIN':
      return <Tag color="red">Quản trị viên</Tag>;
    case 'ACCOUNTANT':
      return <Tag color="blue">Kế toán</Tag>;
    case 'OWNER':
      return <Tag color="gold">Chủ doanh nghiệp</Tag>;
  }
}

export function getAuditCheckLabel(code: AuditCheckCode): string {
  switch (code) {
    case 'SIGNATURE':
      return 'Chữ ký số XMLDSig';
    case 'SIGNING_TIME':
      return 'Thời điểm ký số';
    case 'CA_CHAIN':
      return 'Chuỗi chứng thư số CA';
    case 'MATH':
      return 'Kiểm tra công thức & Thuế GTGT';
    case 'TAX_CODE':
      return 'Tra cứu MST đối tác (VietQR)';
    case 'PDF_CROSSCHECK':
      return 'Đối chiếu nội dung PDF ↔ XML';
  }
}
