import type { ReactNode } from 'react';
import { ClearOutlined, SearchOutlined } from '@ant-design/icons';
import { Button, Input, Space, Typography } from 'antd';

interface TableToolbarProps {
  searchValue: string;
  onSearchChange: (value: string) => void;
  searchPlaceholder: string;
  filters?: ReactNode;
  hasActiveFilters?: boolean;
  onReset?: () => void;
  shownCount?: number;
  totalCount?: number;
  extra?: ReactNode;
}

export function TableToolbar({
  searchValue,
  onSearchChange,
  searchPlaceholder,
  filters,
  hasActiveFilters,
  onReset,
  shownCount,
  totalCount,
  extra,
}: TableToolbarProps) {
  const isFiltering = hasActiveFilters || searchValue.trim().length > 0;

  return (
    <div
      style={{
        display: 'flex',
        flexWrap: 'wrap',
        gap: 12,
        alignItems: 'center',
        justifyContent: 'space-between',
        marginBottom: 12,
      }}
    >
      <Space wrap size={[8, 8]}>
        <Input
          allowClear
          prefix={<SearchOutlined />}
          placeholder={searchPlaceholder}
          value={searchValue}
          onChange={(event) => onSearchChange(event.target.value)}
          style={{ width: 300 }}
          aria-label={searchPlaceholder}
        />
        {filters}
        {onReset && isFiltering && (
          <Button icon={<ClearOutlined />} onClick={onReset}>
            Xóa bộ lọc
          </Button>
        )}
      </Space>
      <Space wrap size={[8, 8]}>
        {shownCount !== undefined && totalCount !== undefined && (
          <Typography.Text type="secondary">
            {isFiltering ? `Hiển thị ${shownCount} / ${totalCount} dòng` : `${totalCount} dòng`}
          </Typography.Text>
        )}
        {extra}
      </Space>
    </div>
  );
}

export function filteredEmptyText(isFiltering: boolean, emptyText: string): string {
  return isFiltering ? 'Không có dòng nào khớp với từ khóa hoặc bộ lọc đã chọn.' : emptyText;
}
