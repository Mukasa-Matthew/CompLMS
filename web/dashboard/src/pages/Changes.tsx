import type { ChangeRow } from '../api';
import { categoryLabel, ChangeFeed, changeCategories } from '../features/ChangeFeed';
import { useApi } from '../hooks';
import { useState } from 'react';
import { PageHeader } from '../ui/PageHeader';
import { Panel } from '../ui/Panel';
import { RefreshMeta } from '../ui/RefreshMeta';
import { ErrorState, Loading } from '../ui/States';
import { Select } from '../ui/Field';

const LIMIT = 200;

export function Changes() {
  const [category, setCategory] = useState('');
  const { data, error, reload, updatedAt } = useApi<ChangeRow[]>(`changes?limit=${LIMIT}${category ? `&category=${encodeURIComponent(category)}` : ''}`, 60);
  return (
    <>
      <PageHeader title="Changes" description="Hardware, Windows, network and software changes reported by computers, newest first." actions={<RefreshMeta updatedAt={updatedAt} onRefresh={reload} />} />
      <Panel
        title={category ? `${categoryLabel(category)} changes` : 'All changes'}
        description={data && data.length === LIMIT ? `Showing the latest ${LIMIT}.` : undefined}
        actions={
          <Select aria-label="Category" value={category} onChange={(e) => setCategory(e.target.value)} className="w-auto">
            <option value="">All categories</option>
            {changeCategories.map((c) => (
              <option key={c} value={c}>
                {categoryLabel(c)}
              </option>
            ))}
          </Select>
        }
      >
        <ErrorState message={error} onRetry={reload} className="m-4" />
        {!data ? !error && <Loading rows={6} /> : <ChangeFeed changes={data} />}
      </Panel>
    </>
  );
}
