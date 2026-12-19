import { useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { WarningOutlined } from '@ant-design/icons';
import { Select, Space, Table, Tag, Typography } from 'antd';
import type { ColumnsType } from 'antd/es/table';
import dayjs from 'dayjs';
import { MaskedField } from '../../components/MaskedField';
import { TableToolbar, filteredEmptyText } from '../../components/TableToolbar';
import type { PriceAnomalyDto } from '../../types';
import { formatCurrency, formatDate } from '../../utils/format';
import { matchesOption, matchesSearch } from '../../utils/tableSearch';

type SpikeLevel = 'DECREASE' | 'UNDER_50' | 'FROM_50_TO_100' | 'OVER_100';

const SPIKE_LEVEL_OPTIONS: { value: SpikeLevel; label: string }[] = [
  { value: 'UNDER_50', label: 'Tăng dưới 50%' },
  { value: 'FROM_50_TO_100', label: 'Tăng từ 50% đến 100%' },
  { value: 'OVER_100', label: 'Tăng trên 100% (gấp đôi trở lên)' },
  { value: 'DECREASE', label: 'Giảm giá' },
];

function getSpikeLevel(percent: number): SpikeLevel {
  if (percent < 0) {
    return 'DECREASE';
  }
  if (percent > 100) {
    return 'OVER_100';
  }
  return percent >= 50 ? 'FROM_50_TO_100' : 'UNDER_50';
}

function spikeColor(level: SpikeLevel): string {
  switch (level) {
    case 'OVER_100':
      return 'error';
    case 'FROM_50_TO_100':
      return 'volcano';
    case 'UNDER_50':
      return 'warning';
    case 'DECREASE':
      return 'blue';
  }
}

const anomalyColumns: ColumnsType<PriceAnomalyDto> = [
  {
    title: 'Hóa đơn',
    key: 'invoice',
    render: (_, r) => (
      <Link to={`/invoices/${r.invoiceId}`}>
        <Typography.Text strong style={{ color: '#1677ff' }}>
          {r.serialCode} — {r.invoiceNumber}
        </Typography.Text>
      </Link>
    ),
  },
  { title: 'Ngày lập', dataIndex: 'issueDate', key: 'issueDate', render: (d: string) => formatDate(d) },
  {
    title: 'Nhà cung cấp',
    key: 'seller',
    render: (_, r) => (
      <Space direction="vertical" size={0}>
        <Typography.Text>{r.sellerName}</Typography.Text>
        <Typography.Text type="secondary" style={{ fontSize: 12 }}>
          <MaskedField value={r.sellerTaxCode} />
        </Typography.Text>
      </Space>
    ),
  },
  { title: 'Mặt hàng / Dịch vụ', dataIndex: 'itemName', key: 'itemName' },
  {
    title: 'Giá trung vị trước đó',
    dataIndex: 'baselineMedianPrice',
    key: 'baselineMedianPrice',
    align: 'right',
    render: (v: number) => formatCurrency(v),
  },
  {
    title: 'Đơn giá hiện tại',
    dataIndex: 'currentUnitPrice',
    key: 'currentUnitPrice',
    align: 'right',
    render: (v: number) => <Typography.Text strong>{formatCurrency(v)}</Typography.Text>,
  },
  {
    title: 'Biến động',
    dataIndex: 'spikePercent',
    key: 'spikePercent',
    align: 'right',
    sorter: (a, b) => a.spikePercent - b.spikePercent,
    defaultSortOrder: 'descend',
    render: (pct: number) => (
      <Tag color={spikeColor(getSpikeLevel(pct))} icon={<WarningOutlined />}>
        {pct > 0 ? '+' : ''}
        {pct.toFixed(1)}%
      </Tag>
    ),
  },
];

export function PriceAnomalyTable({ rows }: { rows: PriceAnomalyDto[] }) {
  const [search, setSearch] = useState('');
  const [level, setLevel] = useState<SpikeLevel | undefined>(undefined);
  const [month, setMonth] = useState<string | undefined>(undefined);

  const monthOptions = useMemo(
    () =>
      Array.from(new Set(rows.map((r) => dayjs(r.issueDate).format('YYYY-MM'))))
        .sort((a, b) => b.localeCompare(a))
        .map((value) => ({ value, label: `Tháng ${dayjs(`${value}-01`).format('MM/YYYY')}` })),
    [rows],
  );

  const filtered = useMemo(
    () =>
      rows.filter(
        (r) =>
          matchesSearch(search, r.itemName, r.sellerName, r.sellerTaxCode, r.invoiceNumber) &&
          matchesOption(level, getSpikeLevel(r.spikePercent)) &&
          matchesOption(month, dayjs(r.issueDate).format('YYYY-MM')),
      ),
    [rows, search, level, month],
  );

  const hasActiveFilters = level !== undefined || month !== undefined;
  const isFiltering = hasActiveFilters || search.trim().length > 0;

  return (
    <>
      <TableToolbar
        searchValue={search}
        onSearchChange={setSearch}
        searchPlaceholder="Tìm mặt hàng, nhà cung cấp, MST"
        hasActiveFilters={hasActiveFilters}
        onReset={() => {
          setSearch('');
          setLevel(undefined);
          setMonth(undefined);
        }}
        shownCount={filtered.length}
        totalCount={rows.length}
        filters={
          <>
            <Select<SpikeLevel>
              allowClear
              placeholder="Mọi mức chênh lệch giá"
              options={SPIKE_LEVEL_OPTIONS}
              value={level}
              onChange={setLevel}
              style={{ width: 250 }}
            />
            <Select<string>
              allowClear
              placeholder="Mọi kỳ phát sinh"
              options={monthOptions}
              value={month}
              onChange={setMonth}
              disabled={monthOptions.length === 0}
              style={{ width: 170 }}
            />
          </>
        }
      />
      <Table<PriceAnomalyDto>
        rowKey={(r) => `${r.invoiceId}-${r.itemName}-${r.currentUnitPrice}`}
        columns={anomalyColumns}
        dataSource={filtered}
        scroll={{ x: 950 }}
        size="small"
        pagination={{ pageSize: 10, showTotal: (total) => `Tổng ${total} cảnh báo` }}
        locale={{
          emptyText: filteredEmptyText(isFiltering, 'Không có mặt hàng nào biến động đơn giá vượt ngưỡng. Mỗi mặt hàng cần ít nhất 3 hóa đơn trước đó của cùng người bán và giá trước đó phải tương đối ổn định để so.'),
        }}
      />
    </>
  );
}
