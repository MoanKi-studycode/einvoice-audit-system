import { useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { Select, Space, Table, Tag, Typography } from 'antd';
import type { ColumnsType } from 'antd/es/table';
import { MaskedField } from '../../components/MaskedField';
import { AuditStatusBadge } from '../../components/StatusBadge';
import { TableToolbar, filteredEmptyText } from '../../components/TableToolbar';
import type {
  AuditStatus,
  ReconciliationMatchedItemDto,
  ReconciliationMismatchItemDto,
  ReconciliationMissingInternalItemDto,
} from '../../types';
import { translateReconciliationMismatch } from '../../utils/auditMessageTranslator';
import { AUDIT_STATUS_OPTIONS } from '../../utils/filterOptions';
import { formatCurrency, formatDate } from '../../utils/format';
import { matchesOption, matchesSearch } from '../../utils/tableSearch';

type MismatchReasonCode =
  | 'AMOUNT_MISMATCH'
  | 'MISSING_IN_GDT'
  | 'STATUS_MISMATCH_GDT_CANCELLED'
  | 'STATUS_MISMATCH_GDT_REPLACED';

const MISMATCH_REASON_OPTIONS: { value: MismatchReasonCode; label: string }[] = [
  { value: 'AMOUNT_MISMATCH', label: 'Lệch số tiền' },
  { value: 'MISSING_IN_GDT', label: 'Thiếu trên CQT' },
  { value: 'STATUS_MISMATCH_GDT_CANCELLED', label: 'Đã bị hủy trên CQT' },
  { value: 'STATUS_MISMATCH_GDT_REPLACED', label: 'Đã bị thay thế trên CQT' },
];

const SEARCH_PLACEHOLDER = 'Tìm số HĐ, ký hiệu, MST, tên người bán';

const GDT_XML_PACKAGE_STATUS = 'GDT_XML';

function formatGdtStatus(status: string): string {
  return status === GDT_XML_PACKAGE_STATUS ? 'Có trong gói XML (không kèm trạng thái)' : status;
}

interface InvoiceKeyFields {
  templateCode: string;
  serialCode: string;
  invoiceNumber: string;
  sellerTaxCode: string;
  sellerName: string | null;
}

function matchesInvoiceKey(query: string, row: InvoiceKeyFields): boolean {
  return matchesSearch(
    query,
    row.invoiceNumber,
    `${row.templateCode}${row.serialCode}`,
    row.serialCode,
    row.sellerTaxCode,
    row.sellerName,
  );
}

function getMismatchReasonTag(reasonCode: string): { color: string; label: string } {
  switch (reasonCode) {
    case 'STATUS_MISMATCH_GDT_CANCELLED':
      return { color: 'error', label: 'Đã bị hủy trên CQT' };
    case 'STATUS_MISMATCH_GDT_REPLACED':
      return { color: 'error', label: 'Đã bị thay thế trên CQT' };
    case 'AMOUNT_MISMATCH':
      return { color: 'error', label: 'Lệch số tiền' };
    default:
      return { color: 'warning', label: 'Thiếu trên CQT' };
  }
}

const matchedColumns: ColumnsType<ReconciliationMatchedItemDto> = [
  {
    title: 'Ký hiệu / Số HĐ',
    key: 'key',
    render: (_, r) => (
      <Link to={`/invoices/${r.internalInvoiceId}`}>
        <Typography.Text strong style={{ color: '#1677ff' }}>
          {r.templateCode}
          {r.serialCode} — {r.invoiceNumber}
        </Typography.Text>
      </Link>
    ),
  },
  { title: 'Ngày lập', dataIndex: 'issueDate', key: 'issueDate', render: (d: string) => formatDate(d) },
  {
    title: 'MST người bán',
    dataIndex: 'sellerTaxCode',
    key: 'sellerTaxCode',
    render: (v: string) => <MaskedField value={v} />,
  },
  { title: 'Tên người bán', dataIndex: 'sellerName', key: 'sellerName' },
  {
    title: 'Tổng tiền nội bộ',
    dataIndex: 'internalTotalAmount',
    key: 'internalTotalAmount',
    align: 'right',
    render: (v: number) => formatCurrency(v),
  },
  {
    title: 'Tổng tiền CQT',
    dataIndex: 'gdtTotalAmount',
    key: 'gdtTotalAmount',
    align: 'right',
    render: (v: number) => formatCurrency(v),
  },
  {
    title: 'Trạng thái',
    dataIndex: 'auditStatus',
    key: 'auditStatus',
    render: (s) => <AuditStatusBadge status={s} />,
  },
];

const missingInternalColumns: ColumnsType<ReconciliationMissingInternalItemDto> = [
  {
    title: 'Ký hiệu / Số HĐ (CQT)',
    key: 'key',
    render: (_, r) => (
      <Typography.Text strong>
        {r.templateCode}
        {r.serialCode} — {r.invoiceNumber}
      </Typography.Text>
    ),
  },
  { title: 'Ngày lập', dataIndex: 'issueDate', key: 'issueDate', render: (d: string | null) => formatDate(d) },
  {
    title: 'MST người bán',
    dataIndex: 'sellerTaxCode',
    key: 'sellerTaxCode',
    render: (v: string) => <MaskedField value={v} />,
  },
  { title: 'Tên người bán', dataIndex: 'sellerName', key: 'sellerName', render: (v: string | null) => v || '—' },
  {
    title: 'Tiền chưa thuế',
    dataIndex: 'gdtTotalBeforeTax',
    key: 'gdtTotalBeforeTax',
    align: 'right',
    render: (v: number) => formatCurrency(v),
  },
  {
    title: 'Thuế GTGT',
    dataIndex: 'gdtTotalVat',
    key: 'gdtTotalVat',
    align: 'right',
    render: (v: number) => formatCurrency(v),
  },
  {
    title: 'Tổng thanh toán CQT',
    dataIndex: 'gdtTotalAmount',
    key: 'gdtTotalAmount',
    align: 'right',
    render: (v: number) => <Typography.Text strong>{formatCurrency(v)}</Typography.Text>,
  },
  {
    title: 'Trạng thái CQT',
    dataIndex: 'gdtStatus',
    key: 'gdtStatus',
    render: (v: string | null) => (v ? <Tag color="orange">{formatGdtStatus(v)}</Tag> : '—'),
  },
];

const mismatchColumns: ColumnsType<ReconciliationMismatchItemDto> = [
  {
    title: 'Ký hiệu / Số HĐ',
    key: 'key',
    render: (_, r) => (
      <Link to={`/invoices/${r.internalInvoiceId}`}>
        <Typography.Text strong style={{ color: '#1677ff' }}>
          {r.templateCode}
          {r.serialCode} — {r.invoiceNumber}
        </Typography.Text>
      </Link>
    ),
  },
  { title: 'Ngày lập', dataIndex: 'issueDate', key: 'issueDate', render: (d: string) => formatDate(d) },
  {
    title: 'MST người bán',
    dataIndex: 'sellerTaxCode',
    key: 'sellerTaxCode',
    render: (v: string) => <MaskedField value={v} />,
  },
  { title: 'Tên người bán', dataIndex: 'sellerName', key: 'sellerName' },
  {
    title: 'Tổng tiền nội bộ',
    dataIndex: 'internalTotalAmount',
    key: 'internalTotalAmount',
    align: 'right',
    render: (v: number) => formatCurrency(v),
  },
  {
    title: 'Tổng tiền CQT',
    dataIndex: 'gdtTotalAmount',
    key: 'gdtTotalAmount',
    align: 'right',
    render: (v: number | null) => (v === null ? <Tag color="red">Không có trên CQT</Tag> : formatCurrency(v)),
  },
  {
    title: 'Nguyên nhân sai lệch',
    key: 'reason',
    render: (_, r) => {
      const badge = getMismatchReasonTag(r.reasonCode);
      const isStatusMismatch =
        r.reasonCode === 'STATUS_MISMATCH_GDT_CANCELLED' ||
        r.reasonCode === 'STATUS_MISMATCH_GDT_REPLACED';
      return (
        <Space direction="vertical" size={2}>
          <Space size={4} wrap>
            <Tag color={badge.color}>{badge.label}</Tag>
            {r.gdtStatus && (
              <Tag color={isStatusMismatch ? 'red' : 'default'}>CQT: {formatGdtStatus(r.gdtStatus)}</Tag>
            )}
          </Space>
          <Typography.Text type="secondary" style={{ fontSize: 12 }}>
            {translateReconciliationMismatch(r)}
          </Typography.Text>
        </Space>
      );
    },
  },
];

export function MatchedResultTable({ rows }: { rows: ReconciliationMatchedItemDto[] }) {
  const [search, setSearch] = useState('');
  const [status, setStatus] = useState<AuditStatus | undefined>(undefined);
  const filtered = useMemo(
    () => rows.filter((r) => matchesInvoiceKey(search, r) && matchesOption(status, r.auditStatus)),
    [rows, search, status],
  );
  const isFiltering = status !== undefined || search.trim().length > 0;

  return (
    <>
      <TableToolbar
        searchValue={search}
        onSearchChange={setSearch}
        searchPlaceholder={SEARCH_PLACEHOLDER}
        hasActiveFilters={status !== undefined}
        onReset={() => {
          setSearch('');
          setStatus(undefined);
        }}
        shownCount={filtered.length}
        totalCount={rows.length}
        filters={
          <Select<AuditStatus>
            allowClear
            placeholder="Tất cả trạng thái kiểm tra"
            options={AUDIT_STATUS_OPTIONS}
            value={status}
            onChange={setStatus}
            style={{ width: 220 }}
          />
        }
      />
      <Table<ReconciliationMatchedItemDto>
        rowKey="internalInvoiceId"
        columns={matchedColumns}
        dataSource={filtered}
        locale={{ emptyText: filteredEmptyText(isFiltering, 'Không có hóa đơn nào khớp hoàn toàn trong kỳ này.') }}
        scroll={{ x: 900 }}
        size="small"
      />
    </>
  );
}

export function MissingInternalResultTable({ rows }: { rows: ReconciliationMissingInternalItemDto[] }) {
  const [search, setSearch] = useState('');
  const [gdtStatus, setGdtStatus] = useState<string | undefined>(undefined);
  const statusOptions = useMemo(
    () =>
      Array.from(new Set(rows.map((r) => r.gdtStatus).filter((v): v is string => Boolean(v))))
        .sort((a, b) => a.localeCompare(b, 'vi'))
        .map((value) => ({ value, label: formatGdtStatus(value) })),
    [rows],
  );
  const filtered = useMemo(
    () => rows.filter((r) => matchesInvoiceKey(search, r) && matchesOption(gdtStatus, r.gdtStatus ?? undefined)),
    [rows, search, gdtStatus],
  );
  const isFiltering = gdtStatus !== undefined || search.trim().length > 0;

  return (
    <>
      <TableToolbar
        searchValue={search}
        onSearchChange={setSearch}
        searchPlaceholder={SEARCH_PLACEHOLDER}
        hasActiveFilters={gdtStatus !== undefined}
        onReset={() => {
          setSearch('');
          setGdtStatus(undefined);
        }}
        shownCount={filtered.length}
        totalCount={rows.length}
        filters={
          <Select<string>
            allowClear
            placeholder="Tất cả trạng thái trên CQT"
            options={statusOptions}
            value={gdtStatus}
            onChange={setGdtStatus}
            disabled={statusOptions.length === 0}
            style={{ width: 240 }}
          />
        }
      />
      <Table<ReconciliationMissingInternalItemDto>
        rowKey={(r) => `${r.sellerTaxCode}-${r.templateCode}-${r.serialCode}-${r.invoiceNumber}`}
        columns={missingInternalColumns}
        dataSource={filtered}
        locale={{
          emptyText: filteredEmptyText(isFiltering, 'Mọi hóa đơn trên CQT đều đã có trong hệ thống.'),
        }}
        scroll={{ x: 960 }}
        size="small"
      />
    </>
  );
}

export function MismatchResultTable({ rows }: { rows: ReconciliationMismatchItemDto[] }) {
  const [search, setSearch] = useState('');
  const [reason, setReason] = useState<MismatchReasonCode | undefined>(undefined);
  const filtered = useMemo(
    () => rows.filter((r) => matchesInvoiceKey(search, r) && matchesOption<string>(reason, r.reasonCode)),
    [rows, search, reason],
  );
  const isFiltering = reason !== undefined || search.trim().length > 0;

  return (
    <>
      <TableToolbar
        searchValue={search}
        onSearchChange={setSearch}
        searchPlaceholder={SEARCH_PLACEHOLDER}
        hasActiveFilters={reason !== undefined}
        onReset={() => {
          setSearch('');
          setReason(undefined);
        }}
        shownCount={filtered.length}
        totalCount={rows.length}
        filters={
          <Select<MismatchReasonCode>
            allowClear
            placeholder="Tất cả nguyên nhân sai lệch"
            options={MISMATCH_REASON_OPTIONS}
            value={reason}
            onChange={setReason}
            style={{ width: 240 }}
          />
        }
      />
      <Table<ReconciliationMismatchItemDto>
        rowKey="internalInvoiceId"
        columns={mismatchColumns}
        dataSource={filtered}
        locale={{ emptyText: filteredEmptyText(isFiltering, 'Không có hóa đơn nào bị lệch hoặc thiếu trên CQT.') }}
        scroll={{ x: 960 }}
        size="small"
      />
    </>
  );
}
