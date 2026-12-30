import SearchAutocomplete from './SearchAutocomplete';
import React from 'react';
import PropTypes from 'prop-types';
import Icon from '@/shared/components/ui/Icon';

const POPULAR_TAGS = ['Toán', 'IELTS', 'Lập trình', 'Vật lý'];

export default function HeroSection({ subjects, searchKeyword, setSearchKeyword, onSearchSubmit }) {
  const submitSearch = (value) => {
    const nextValue = value.trim();
    setSearchKeyword(nextValue);
    onSearchSubmit(nextValue);
  };

  return (
    <section className="mkt-hero" aria-labelledby="marketplace-heading">
      <div className="page-shell relative z-10 focus-within:z-30">
        <div className="grid items-center gap-6 py-3 sm:py-8 lg:min-h-[450px] lg:grid-cols-[minmax(0,1.05fr)_minmax(420px,.95fr)] lg:gap-14 lg:py-8">
          <div className="max-w-[720px] min-w-0">
            <h1 id="marketplace-heading" className="mkt-display text-[22px] leading-[1.2] tracking-[-0.02em] text-[color:var(--mkt-ink)] sm:text-[44px] sm:leading-[1.12] lg:text-[54px] lg:leading-[1.1] lg:tracking-[-0.025em]">
              Đúng người dạy.{' '}
              <span className="text-[color:var(--mkt-cobalt)] sm:block">Đúng cách bạn học.</span>
            </h1>

            <p className="mt-1 max-w-[600px] text-[13px] leading-snug text-[color:var(--mkt-body)] sm:mt-5 sm:text-[17px] sm:leading-7">
              Tìm gia sư đã duyệt theo môn và ngân sách.
            </p>

            <form
              className="relative mkt-search mt-2.5 sm:mt-8"
              role="search"
              aria-label="Tìm kiếm gia sư"
              onSubmit={(event) => {
                event.preventDefault();
                submitSearch(searchKeyword);
              }}
            >
              <Icon name="search" size="md" strokeWidth={1.8} className="mkt-search-icon" />
              <label htmlFor="marketplace-search" className="sr-only">Môn học hoặc tên gia sư</label>
              <SearchAutocomplete
                subjects={subjects}
                onSelect={(value) => { setSearchKeyword(value); onSearchSubmit(value); }}
                id="marketplace-search"
                type="search"
                value={searchKeyword}
                onChange={(event) => setSearchKeyword(event.target.value)}
                placeholder="Nhập môn học hoặc tên gia sư"
                className="mkt-search-input"
              />
              <button type="submit" className="mkt-search-button" aria-label="Tìm gia sư">
                <span>Tìm gia sư</span>
                <Icon name="arrow_forward" size="sm" strokeWidth={1.9} />
              </button>
            </form>

            <div className="mt-1.5 flex items-center gap-1 overflow-x-auto no-scrollbar sm:mt-4 sm:flex-wrap sm:gap-2.5 sm:overflow-visible">
              <span className="shrink-0 text-[12px] font-semibold text-[color:var(--mkt-muted)]">Tìm nhiều:</span>
              {POPULAR_TAGS.map((tag) => (
                <button key={tag} type="button" onClick={() => submitSearch(tag)} className="mkt-popular-link shrink-0">
                  {tag}
                </button>
              ))}
            </div>
          </div>

          <div className="mkt-hero-visual hidden lg:block">
            <img
              src="/images/transparent-student-clean.png"
              alt="Học viên đang học trực tuyến cùng TutorHub"
              width="1200"
              height="896"
              className="mkt-hero-image"
              loading="eager"
            />
          </div>
        </div>
      </div>
    </section>
  );
}

HeroSection.propTypes = {
  subjects: PropTypes.array.isRequired,
  searchKeyword: PropTypes.string.isRequired,
  setSearchKeyword: PropTypes.func.isRequired,
  onSearchSubmit: PropTypes.func.isRequired,
};
