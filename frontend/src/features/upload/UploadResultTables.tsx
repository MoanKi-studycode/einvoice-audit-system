import { useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { FileTextOutlined } from '@ant-design/icons';
import { Button, Select, Space, Table, Tag, Typography } from 'antd';
import type { ColumnsType } from 'antd/es/table';
import { AuditStatusBadge } from '../../components/StatusBadge';
import { TableToolbar, filteredEmptyText } from '../../components/TableToolbar';
import type { AuditStatus, ProcessedFileItemDto, RejectedFileItemDto, SkippedDuplicateItemDto } from '../../types';
import { translateUploadRejectedFile, translateUploadWarning } from '../../utils/auditMessageTranslator';
import { AUDIT_STATUS_OPTIONS } from '../../utils/filterOptions';
import { matchesOption, matchesSearch } from '../../utils/tableSearch';

const FILENAME_PLACEHOLDER = 'Tìm theo tên tệp';

export function translateOutcome(outcome: string): { label: string; color: string } {
  switch (outcome) {
    case 'CREATED_OR_PAIRED':
      return { label: 'Đã tạo / Ghép cặp XML', color: 'green' };
    case 'PAIRED_WITH_XML':
      return { label: 'Đã ghép cặp PDF ↔ XML', color: 'blue' };
    case 'PAIRED_WITH_PDF':
      return { label: 'Đã đính kèm PDF', color: 'cyan' };
    case 'CREATED_PENDING_XML':
      return { label: 'Tạo mới (Chờ XML)', color: 'processing' };
    case 'CREATED_MANUAL_REVIEW':
      return { label: 'PDF scan (Nhập thủ công)', color: 'purple' };
    default:
      return { label: outcome, color: 'default' };
  }
}

const processedColumns: ColumnsType<ProcessedFileItemDto> = [
  {
    title: 'Tên tệp',
    dataIndex: 'filename',
    key: 'filename',
    render: (name: string) => (
      <Space>
        <FileTextOutlined />
        <Typography.Text strong>{name}</Typography.Text>
      </Space>
    ),
  },
  {
    title: 'Kết quả xử lý',
    dataIndex: 'outcome',
    key: 'outcome',
    render: (outcome: string) => {
      const info = translateOutcome(outcome);
      return <Tag color={info.color}>{info.label}</Tag>;
    },
  },
  {
    title: 'Trạng thái kiểm tra',
    dataIndex: 'auditStatus',
    key: 'auditStatus',
    render: (status) => <AuditStatusBadge status={status} />,
  },
  {
    title: 'Cảnh báo / Ghi chú',
    dataIndex: 'warnings',
    key: 'warnings',
    render: (warnings: string[]) =>
      warnings.length === 0 ? (
        <Typography.Text type="secondary">Không có</Typography.Text>
      ) : (
        <Space direction="vertical" size={4}>
          {warnings.map((w, idx) => (
            <Tag key={idx} color="orange" style={{ whiteSpace: 'normal' }}>
              {translateUploadWarning(w)}
            </Tag>
          ))}
        </Space>
      ),
  },
  {
    title: 'Thao tác',
    key: 'action',
    width: 130,
    render: (_, record) => (
      <Link to={`/invoices/${record.invoiceId}`}>
        <Button type="link" size="small">
          Xem hóa đơn
        </Button>
      </Link>
    ),
  },
];

const duplicateColumns: ColumnsType<SkippedDuplicateItemDto> = [
  { title: 'Tên tệp', dataIndex: 'filename', key: 'filename' },
  {
    title: 'Trạng thái',
    dataIndex: 'outcome',
    key: 'outcome',
    render: () => <Tag color="default">Tệp đã tồn tại (Bỏ qua)</Tag>,
  },
  {
    title: 'Mã toàn vẹn tệp',
    dataIndex: 'sha256Hash',
    key: 'sha256Hash',
    render: (hash: string) => <Typography.Text code>{hash.slice(0, 16)}...</Typography.Text>,
  },
  {
    title: 'Hóa đơn hiện hữu',
    key: 'invoiceId',
    render: (_, record) => (
      <Link to={`/invoices/${record.invoiceId}`}>
        <Button type="link" size="small">
          Mở hóa đơn
        </Button>
      </Link>
    ),
  },
];

const rejectedColumns: ColumnsType<RejectedFileItemDto> = [
  { title: 'Tên tệp', dataIndex: 'filename', key: 'filename' },
  {
    title: 'Loại lỗi',
    dataIndex: 'errorCode',
    key: 'errorCode',
    render: (code: string, record) => {
      const translated = translateUploadRejectedFile(record);
      return (
        <Space size={4} wrap>
          <Tag color="error">{translated.codeLabel}</Tag>
          {translated.codeLabel !== code && (
            <Typography.Text type="secondary" code style={{ fontSize: 11 }}>
              {code}
            </Typography.Text>
          )}
        </Space>
      );
    },
  },
  {
    title: 'Lý do từ chối',
    dataIndex: 'reason',
    key: 'reason',
    render: (_, record) => translateUploadRejectedFile(record).message,
  },
];

export function ProcessedFilesTable({ rows }: { rows: ProcessedFileItemDto[] }) {
  const [search, setSearch] = useState('');
  const [status, setStatus] = useState<AuditStatus | undefined>(undefined);
  const [withWarnings, setWithWarnings] = useState<'WITH' | 'WITHOUT' | undefined>(undefined);
  const filtered = useMemo(
    () =>
      rows.filter(
        (r) =>
          matchesSearch(search, r.filename, translateOutcome(r.outcome).label) &&
          matchesOption(status, r.auditStatus) &&
          matchesOption(withWarnings, r.warnings.length > 0 ? 'WITH' : 'WITHOUT'),
      ),
    [rows, search, status, withWarnings],
  );
  const hasActiveFilters = status !== undefined || withWarnings !== undefined;

  return (
    <>
      <TableToolbar
        searchValue={search}
        onSearchChange={setSearch}
        searchPlaceholder={FILENAME_PLACEHOLDER}
        hasActiveFilters={hasActiveFilters}
        onReset={() => {
          setSearch('');
          setStatus(undefined);
          setWithWarnings(undefined);
        }}
        shownCount={filtered.length}
        totalCount={rows.length}
        filters={
          <>
            <Select<AuditStatus>
              allowClear
              placeholder="Tất cả trạng thái kiểm tra"
              options={AUDIT_STATUS_OPTIONS}
              value={status}
              onChange={setStatus}
              style={{ width: 220 }}
            />
            <Select<'WITH' | 'WITHOUT'>
              allowClear
              placeholder="Có hoặc không có cảnh báo"
              options={[
                { value: 'WITH', label: 'Có cảnh báo / ghi chú' },
                { value: 'WITHOUT', label: 'Không có cảnh báo' },
              ]}
              value={withWarnings}
              onChange={setWithWarnings}
              style={{ width: 220 }}
            />
          </>
        }
      />
      <Table<ProcessedFileItemDto>
        rowKey={(r) => `${r.invoiceId}-${r.filename}`}
        columns={processedColumns}
        dataSource={filtered}
        locale={{
          emptyText: filteredEmptyText(hasActiveFilters || search.trim().length > 0, 'Không có tệp nào được xử lý.'),
        }}
        pagination={{ pageSize: 20, hideOnSinglePage: true }}
        size="small"
      />
    </>
  );
}

export function DuplicateFilesTable({ rows }: { rows: SkippedDuplicateItemDto[] }) {
  const [search, setSearch] = useState('');
  const filtered = useMemo(() => rows.filter((r) => matchesSearch(search, r.filename, r.sha256Hash)), [rows, search]);

  return (
    <>
      <TableToolbar
        searchValue={search}
        onSearchChange={setSearch}
        searchPlaceholder="Tìm theo tên tệp hoặc mã toàn vẹn"
        onReset={() => setSearch('')}
        shownCount={filtered.length}
        totalCount={rows.length}
      />
      <Table<SkippedDuplicateItemDto>
        rowKey={(r) => `${r.sha256Hash}-${r.filename}`}
        columns={duplicateColumns}
        dataSource={filtered}
        locale={{ emptyText: filteredEmptyText(search.trim().length > 0, 'Không có tệp nào bị trùng lặp.') }}
        pagination={{ pageSize: 20, hideOnSinglePage: true }}
        size="small"
      />
    </>
  );
}

export function RejectedFilesTable({ rows }: { rows: RejectedFileItemDto[] }) {
  const [search, setSearch] = useState('');
  const [errorType, setErrorType] = useState<string | undefined>(undefined);
  const errorOptions = useMemo(
    () =>
      Array.from(new Set(rows.map((r) => translateUploadRejectedFile(r).codeLabel)))
        .sort((a, b) => a.localeCompare(b, 'vi'))
        .map((label) => ({ value: label, label })),
    [rows],
  );
  const filtered = useMemo(
    () =>
      rows.filter((r) => {
        const translated = translateUploadRejectedFile(r);
        return matchesSearch(search, r.filename, translated.message) && matchesOption(errorType, translated.codeLabel);
      }),
    [rows, search, errorType],
  );

  return (
    <>
      <TableToolbar
        searchValue={search}
        onSearchChange={setSearch}
        searchPlaceholder="Tìm theo tên tệp hoặc lý do từ chối"
        hasActiveFilters={errorType !== undefined}
        onReset={() => {
          setSearch('');
          setErrorType(undefined);
        }}
        shownCount={filtered.length}
        totalCount={rows.length}
        filters={
          <Select<string>
            allowClear
            placeholder="Tất cả loại lỗi"
            options={errorOptions}
            value={errorType}
            onChange={setErrorType}
            disabled={errorOptions.length === 0}
            style={{ width: 240 }}
          />
        }
      />
      <Table<RejectedFileItemDto>
        rowKey={(r) => `${r.filename}-${r.errorCode}`}
        columns={rejectedColumns}
        dataSource={filtered}
        locale={{
          emptyText: filteredEmptyText(
            errorType !== undefined || search.trim().length > 0,
            'Không có tệp nào bị từ chối.',
          ),
        }}
        pagination={{ pageSize: 20, hideOnSinglePage: true }}
        size="small"
      />
    </>
  );
}
