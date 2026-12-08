'use strict';

const $ = (selector) => document.querySelector(selector);
const $$ = (selector) => [...document.querySelectorAll(selector)];

const state = {
    page: 'journal',
    groups: [],
    students: [],
    subjects: [],
    periods: [],
    grades: [],
    imports: [],
    changes: [],
    curriculumStatus: null,
    periodId: null,
    groupId: null,
    groupSearch: '',
    studentSearch: '',
    journalSearch: '',
    journalGroupId: '',
    journalSubjectId: '',
    journalValue: '',
    subjectSearch: '',
    selectedStudent: null,
    importFile: null,
    importGroup: '',
    importPreview: null
};

const titles = {
    journal: ['Журнал', 'Журнал оценок', 'Поиск, фильтрация и редактирование оценок'],
    people: ['Группы и студенты', 'Группы и студенты', 'Выбор группы и результаты студентов'],
    subjects: ['Дисциплины и часы', 'Дисциплины и часы', 'Учебные часы и история изменений'],
    exchange: ['Импорт', 'Импорт оценок', 'Загрузка и обновление данных из Omni']
};

function safe(value) {
    return String(value ?? '').replace(/[&<>"']/g, char => ({
        '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;'
    })[char]);
}

function notification(message, isError = false) {
    const toast = $('#toast');
    toast.textContent = message;
    toast.classList.add('visible');
    toast.style.background = isError ? '#bf4750' : '#243b65';
    clearTimeout(notification.timer);
    notification.timer = setTimeout(() => toast.classList.remove('visible'), 3600);
}

async function api(path, options = {}) {
    const headers = { 'X-Omni-Request': '1', ...options.headers };
    if (options.body && !(options.body instanceof FormData)) {
        headers['Content-Type'] = 'application/json';
    }
    const response = await fetch('/api' + path, {
        credentials: 'same-origin', ...options, headers
    });
    if (response.status === 401) {
        window.location.replace('/index.html');
        throw new Error('Сессия закончилась.');
    }
    if (!response.ok) {
        let message = `Ошибка HTTP ${response.status}`;
        try {
            const body = await response.json();
            message = body.error || body.title || message;
        } catch { /* The server can return an empty response. */ }
        throw new Error(message);
    }
    return response.status === 204 ? null : response.json();
}

function selectOptions(items, current, all = null) {
    const empty = all == null ? '' : `<option value="">${safe(all)}</option>`;
    return empty + items.map(item => {
        const id = typeof item === 'object' ? item.id : item;
        const name = typeof item === 'object' ? item.name : item;
        return `<option value="${safe(id)}" ${String(id) === String(current) ? 'selected' : ''}>${safe(name)}</option>`;
    }).join('');
}

function table(columns, rows, empty = 'Ничего не найдено') {
    const header = columns.map(name => `<th>${name}</th>`).join('');
    const body = rows.length ? rows.join('') :
        `<tr><td colspan="${columns.length}" class="empty">${safe(empty)}</td></tr>`;
    return `<div class="table-wrap"><table><thead><tr>${header}</tr></thead><tbody>${body}</tbody></table></div>`;
}

function panel(title, body, actions = '') {
    return `<section class="panel"><div class="panel-head"><h2>${title}</h2>${actions}</div>${body}</section>`;
}

function gradeBadge(value) {
    const color = value === '2' ? 'red' : value === '5' || value === 'зач' ? 'green' : '';
    return `<span class="badge ${color}">${safe(value)}</span>`;
}

function average(grades) {
    const numeric = grades.map(item => Number(item.value))
        .filter(value => Number.isInteger(value) && value >= 2 && value <= 5);
    if (!numeric.length) return '—';
    return (numeric.reduce((sum, value) => sum + value, 0) / numeric.length).toFixed(2);
}

function statsCard(label, value, description) {
    return `<div class="stat"><span class="label">${label}</span><strong class="value">${value}</strong><div class="detail">${description}</div></div>`;
}

async function refresh() {
    const [groups, subjects, periods, students, imports, changes, curriculumStatus] = await Promise.all([
        api('/groups'), api('/subjects'), api('/periods'), api('/students'),
        api('/imports'), api('/changes'), api('/curriculum/status')
    ]);
    Object.assign(state, {
        groups, subjects, periods, students, imports, changes, curriculumStatus
    });
    if (!state.periodId || !periods.some(period => period.id === state.periodId)) {
        state.periodId = periods[0]?.id ?? null;
    }
    if (!state.groupId || !groups.some(group => group.id === state.groupId)) {
        state.groupId = groups[0]?.id ?? null;
    }
    await refreshGrades();
    $('#global-period').innerHTML = selectOptions(state.periods, state.periodId);
}

async function refreshGrades() {
    state.grades = await api(`/grades?periodId=${state.periodId ?? ''}`);
}

function journalPage() {
    const rows = state.grades.filter(item => {
        if (state.journalSearch && !item.studentName.toLowerCase().includes(state.journalSearch.toLowerCase())) return false;
        if (state.journalGroupId && item.groupId !== Number(state.journalGroupId)) return false;
        if (state.journalSubjectId && item.subjectId !== Number(state.journalSubjectId)) return false;
        if (state.journalValue && item.value !== state.journalValue) return false;
        return true;
    });
    const gradesRows = rows.map(item => `<tr>
        <td><strong>${safe(item.studentName)}</strong></td>
        <td>${safe(item.group)}</td>
        <td>${safe(item.subjectName)}
            <span class="small-muted">· столбец ${item.columnIndex ?? '—'}</span></td>
        <td>${gradeBadge(item.value)}</td>
        <td><button class="text-button" data-edit="${item.id}">Изменить</button></td>
    </tr>`);
    const totalFailed = state.grades.filter(item => item.value === '2').length;
    const stats = `<div class="stats">
        ${statsCard('Студентов', state.students.length, 'Во всех группах')}
        ${statsCard('Средний балл', average(state.grades), 'За выбранный период')}
        ${statsCard('Групп', state.groups.length, 'Учебные группы')}
        ${statsCard('Оценок «2»', totalFailed, 'По журналу')}
    </div>`;
    const filters = `<div class="toolbar">
        <input id="journal-search" class="field search" placeholder="Поиск по фамилии" value="${safe(state.journalSearch)}">
        <select id="journal-group" class="field">${selectOptions(state.groups, state.journalGroupId, 'Все группы')}</select>
        <select id="journal-subject" class="field">${selectOptions(state.subjects, state.journalSubjectId, 'Все предметы')}</select>
        <select id="journal-value" class="field">${selectOptions(['2','3','4','5','зач','незач','н/а'], state.journalValue, 'Все оценки')}</select>
    </div>`;
    return stats + panel('Оценки студентов', filters + table(
        ['Студент', 'Группа', 'Дисциплина', 'Оценка', ''], gradesRows,
        'В выбранном периоде оценок пока нет'
    ), `<span class="small-muted">${rows.length} записей</span>`);
}

function peoplePage() {
    const matches = state.groups.filter(group => group.name.toLowerCase().includes(state.groupSearch.toLowerCase()));
    const chosen = matches.find(group => group.id === state.groupId) ?? matches[0];
    if (chosen) state.groupId = chosen.id;
    const members = state.students.filter(student => student.groupId === chosen?.id &&
        student.fullName.toLowerCase().includes(state.studentSearch.toLowerCase()));
    const rows = members.map(student => {
        const grades = state.grades.filter(grade => grade.studentId === student.id);
        return `<tr><td><strong>${safe(student.fullName)}</strong></td>
            <td>${grades.length}</td><td>${average(grades)}</td>
            <td><button class="text-button" data-student="${student.id}">Оценки →</button></td></tr>`;
    });
    return panel('Выбор группы', `<div class="toolbar">
        <input class="field search" id="group-search" value="${safe(state.groupSearch)}" placeholder="Поиск группы">
        <select id="people-group" class="field">${selectOptions(matches, chosen?.id)}</select>
        <span class="small-muted">Всего групп: ${state.groups.length}</span>
    </div>`, '<button class="btn" data-action="group-add">+ Группа</button>') +
    panel(`Студенты · ${safe(chosen?.name ?? 'Выберите группу')}`, `<div class="toolbar">
        <input id="student-search" class="field search" placeholder="Поиск по ФИО" value="${safe(state.studentSearch)}">
    </div>${table(['ФИО', 'Оценок', 'Средний балл', ''], rows, 'Студентов не найдено')}`,
    '<button class="btn" data-action="student-add">+ Студент</button>');
}

function subjectsPage() {
    const matching = state.subjects.filter(item =>
        [item.name, item.group, item.period].some(value =>
            value.toLowerCase().includes(state.subjectSearch.toLowerCase())));

    const rows = matching.map(item => `<tr>
        <td><strong>${safe(item.name)}</strong></td>
        <td>${safe(item.group)}</td>
        <td>${safe(item.period)}</td>
        <td>${item.columnIndex}</td>
        <td>${item.studyHours ?? '—'}${item.studyHours == null ? '' : ' ч.'}</td>
        <td>${item.hoursUpdatedAt
            ? new Date(item.hoursUpdatedAt).toLocaleString('ru-RU') : '—'}</td>
    </tr>`);

    const historyRows = state.changes.map(change => `<tr>
        <td>${new Date(change.changedAt).toLocaleString('ru-RU')}</td>
        <td>${safe(change.type)}</td>
        <td>${safe(change.studentName === '—' ? change.subjectName
            : change.studentName + ' · ' + change.subjectName)}</td>
        <td>${safe(change.groupName)}<br><span class="small-muted">${safe(change.periodName)}</span></td>
        <td>${safe(change.oldValue)} → <strong>${safe(change.newValue)}</strong></td>
        <td class="history-reason">${safe(change.reason)}<br>
            <span class="small-muted">${safe(change.changedBy)}</span></td>
    </tr>`);

    const status = state.curriculumStatus;
    const statusText = status ? `${safe(status.source)} · ${safe(status.status)}` : '—';
    const hours = panel('Дисциплины и учебные часы', `
        <div class="toolbar">
            <input id="subject-search" class="field search"
                placeholder="Название, группа или период"
                value="${safe(state.subjectSearch)}">
        </div>
        <p class="sync-status">Источник часов: ${statusText}</p>
        ${table(['Дисциплина', 'Группа', 'Период', 'Столбец Excel', 'Часы', 'Обновлено'], rows)}
    `, `<span class="small-muted">${matching.length} дисциплин</span>`);

    return hours + panel('История изменений', `
        ${table(['Когда', 'Тип', 'Студент / дисциплина', 'Группа / период',
            'Было → стало', 'Причина / автор'], historyRows,
            'Изменений пока нет')}
    `, '<span class="small-muted">Изменения оценок и учебных часов</span>');
}

function importPage() {
    const historyRows = state.imports.map(item => `<tr><td><strong>${safe(item.fileName)}</strong></td>
        <td>${safe(item.group)}</td><td>${safe(item.period)}</td>
        <td>${new Date(item.importedAt).toLocaleString('ru-RU')}</td>
        <td>+${item.insertedCount} / ↻${item.replacedCount} / −${item.removedCount}</td></tr>`);
    return panel('Импорт оценок из Omni', `<div class="panel-body">
        <div class="upload-area"><div class="upload-icon">⇧</div>
            <label for="import-file"><strong>Выберите Excel-файл (.xlsx)</strong></label>
            <input type="file" id="import-file" accept=".xlsx">
        </div>
        <div class="form-item"><label for="import-group">Учебная группа</label>
            <input id="import-group" class="field" list="groups-hints" value="${safe(state.importGroup)}" placeholder="Например, ИСП-23-1">
            <datalist id="groups-hints">${state.groups.map(x => `<option value="${safe(x.name)}"></option>`).join('')}</datalist>
        </div>
        <div class="action-row"><button class="btn primary" data-action="import-preview">Проверить файл</button></div>
        <div id="preview-result"></div>
    </div>`) + panel('История загрузок', table(
        ['Файл', 'Группа', 'Учебный период', 'Дата', 'Добавлено / заменено / удалено'], historyRows,
        'Файлы ещё не загружались'
    ));
}

function render() {
    const [breadcrumb, title, description] = titles[state.page];
    $('#breadcrumb').textContent = breadcrumb;
    $('#page-title').textContent = title;
    $('#page-description').textContent = description;
    $$('.nav-item').forEach(button => button.classList.toggle('active', button.dataset.page === state.page));
    $('#page-actions').innerHTML = state.page === 'journal' ?
        '<button class="btn primary" data-action="export">Экспорт CSV</button> <button class="btn" data-action="grade-add">+ Оценка</button>' : '';
    const pages = { journal: journalPage, people: peoplePage, subjects: subjectsPage, exchange: importPage };
    $('#page-content').innerHTML = pages[state.page]();
    bindInputs();
}

function bindSearch(selector, stateKey) {
    const element = $(selector);
    if (!element) return;
    element.addEventListener('input', event => {
        const position = event.target.selectionStart;
        state[stateKey] = event.target.value;
        render();
        const replacement = $(selector);
        replacement?.focus();
        replacement?.setSelectionRange(position, position);
    });
}

function bindInputs() {
    bindSearch('#journal-search', 'journalSearch');
    bindSearch('#student-search', 'studentSearch');
    bindSearch('#subject-search', 'subjectSearch');
    bindSearch('#group-search', 'groupSearch');
    for (const [selector, key] of [
        ['#journal-group', 'journalGroupId'],
        ['#journal-subject', 'journalSubjectId'],
        ['#journal-value', 'journalValue'],
        ['#people-group', 'groupId']
    ]) {
        $(selector)?.addEventListener('change', event => {
            state[key] = key === 'groupId' ? Number(event.target.value) : event.target.value;
            render();
        });
    }
    $('#import-file')?.addEventListener('change', event => {
        state.importFile = event.target.files[0] || null;
        state.importPreview = null;
    });
    $('#import-group')?.addEventListener('input', event => {
        state.importGroup = event.target.value;
        state.importPreview = null;
    });
}

function openModal(title, body, onSubmit) {
    const root = $('#modal-root');
    root.innerHTML = `<div class="modal-backdrop"><form class="modal-card" id="modal-form">
        <div class="modal-head"><h2>${safe(title)}</h2><button class="icon-close" type="button" id="modal-close">×</button></div>
        <div class="modal-content">${body}</div>
        <div class="modal-actions"><button type="button" class="btn" id="modal-cancel">Отмена</button>
        <button class="btn primary" type="submit">Сохранить</button></div>
    </form></div>`;
    const close = () => root.innerHTML = '';
    $('#modal-close').onclick = close;
    $('#modal-cancel').onclick = close;
    $('#modal-form').addEventListener('submit', async event => {
        event.preventDefault();
        const submit = $('#modal-form button[type="submit"]');
        submit.disabled = true;
        try {
            await onSubmit(new FormData(event.target));
            close();
            await refresh();
            render();
        } catch (error) {
            notification(error.message, true);
            submit.disabled = false;
        }
    });
}

async function showStudentGrades(studentId) {
    const result = await api(`/students/${studentId}/grades?periodId=${state.periodId}`);
    const rows = result.grades.map(item => `<tr><td>${safe(item.subject)}
        <span class="small-muted">· столбец ${item.columnIndex ?? '—'}</span></td>
        <td>${item.hours ?? '—'}</td><td>${gradeBadge(item.value)}</td>
        <td><button class="text-button" data-modal-edit="${item.id}">Изменить</button></td></tr>`);
    const root = $('#modal-root');
    root.innerHTML = `<div class="modal-backdrop"><div class="modal-card modal-wide">
        <div class="modal-head"><div><h2>${safe(result.fullName)}</h2><span class="small-muted">${safe(result.group)}</span></div>
            <button type="button" id="student-close" class="icon-close">×</button></div>
        <div class="modal-content">${table(['Дисциплина', 'Часы', 'Оценка', ''], rows,
            'У студента пока нет оценок в этом периоде')}</div>
        <div class="modal-actions"><button class="btn primary" id="student-export">Экспорт оценок</button>
            <button class="btn" id="student-import">Импорт из Omni</button></div>
    </div></div>`;
    $('#student-close').onclick = () => root.innerHTML = '';
    $('#student-export').onclick = () => exportStudent(result);
    $('#student-import').onclick = () => {
        state.importGroup = result.group;
        state.page = 'exchange';
        root.innerHTML = '';
        render();
    };
}

function exportStudent(result) {
    const rows = [['Дисциплина', 'Столбец', 'Часы', 'Оценка'], ...result.grades.map(x => [x.subject, x.columnIndex ?? '', x.hours ?? '', x.value])];
    downloadCsv(rows, `omni_${result.id}.csv`);
}

function downloadCsv(rows, filename) {
    const csv = '\ufeff' + rows.map(row => row.map(value => `"${String(value ?? '').replaceAll('"', '""')}"`).join(';')).join('\r\n');
    const url = URL.createObjectURL(new Blob([csv], { type: 'text/csv;charset=utf-8' }));
    const anchor = document.createElement('a');
    anchor.href = url;
    anchor.download = filename;
    anchor.click();
    setTimeout(() => URL.revokeObjectURL(url), 1500);
}

function gradeForm(grade = null) {
    const selectedStudent = grade?.studentId ?? state.students.find(x => x.groupId === state.groupId)?.id ?? '';
    return `<div class="form-item"><label>Студент</label>
        <select class="field" name="studentId" ${grade ? 'disabled' : ''} required>${selectOptions(state.students.map(x => ({
            id: x.id, name: `${x.fullName} · ${x.group}`
        })), selectedStudent)}</select></div>
        <div class="form-item"><label>Дисциплина</label>
        <select class="field" name="subjectId" ${grade ? 'disabled' : ''} required>
            ${selectOptions(state.subjects.filter(item => item.period ===
                state.periods.find(period => period.id === state.periodId)?.name).map(item => ({
                id: item.id,
                name: `${item.name} · ${item.group} · столбец ${item.columnIndex}`
            })), grade?.subjectId)}</select></div>
        <div class="form-item"><label>Оценка</label>
        <select class="field" name="value" required>
            ${selectOptions(['2','3','4','5','зач','незач','н/а'], grade?.value)}</select></div>
        ${grade ? `<div class="form-item"><label>Причина изменения</label>
            <textarea class="field reason-field" name="reason" rows="3"
                maxlength="500" required placeholder="Например: исправление ошибочной оценки"></textarea></div>` : ''}`;
}

async function createOrEditGrade(id = null) {
    const grade = id == null ? null : state.grades.find(x => x.id === id);
    openModal(grade ? 'Изменить оценку' : 'Добавить оценку', gradeForm(grade), async form => {
        if (grade) {
            await api(`/grades/${id}`, {
                method: 'PUT',
                body: JSON.stringify({ value: form.get('value'), reason: form.get('reason') })
            });
        } else {
            await api('/grades', { method: 'POST', body: JSON.stringify({
                studentId: Number(form.get('studentId')),
                subjectId: Number(form.get('subjectId')),
                periodId: state.periodId,
                value: form.get('value')
            }) });
        }
        notification('Оценка сохранена.');
    });
}

async function importPreview() {
    if (!state.importFile) throw new Error('Выберите XLSX-файл.');
    if (!state.importGroup.trim()) throw new Error('Укажите группу.');
    const form = new FormData();
    form.append('file', state.importFile);
    state.importPreview = await api('/imports/preview', { method: 'POST', body: form });
    const preview = state.importPreview;
    const errors = preview.errors.length ? `<div class="form-error">${preview.errors.map(safe).join('<br>')}</div>` : '';
    $('#preview-result').innerHTML = `<div class="preview-card">
        <h3>Предварительная проверка</h3>
        <p>Студентов: <b>${preview.students.length}</b> · Дисциплин: <b>${preview.subjects.length}</b> · Оценок: <b>${preview.gradeCount}</b></p>
        ${errors}
        <p class="small-muted">Каждый столбец файла — отдельная дисциплина, даже если названия совпадают.
            При повторном импорте будут обновлены результаты этой группы и периода по соответствующим столбцам.
            Пустые значения удаляют прежние оценки. Изменения записываются в историю с указанием файла.</p>
        <button class="btn primary" data-action="import-apply" ${preview.errors.length || preview.gradeCount === 0 ? 'disabled' : ''}>Подтвердить замену и загрузить</button>
    </div>`;
}

async function importApply() {
    if (!state.importPreview || !state.importFile) throw new Error('Сначала проверьте файл.');
    const ok = window.confirm(`Заменить оценки группы «${state.importGroup}» за выбранный период по дисциплинам файла?`);
    if (!ok) return;
    const form = new FormData();
    form.append('file', state.importFile);
    form.append('group', state.importGroup.trim());
    form.append('periodId', String(state.periodId));
    const result = await api('/imports/apply', { method: 'POST', body: form });
    notification(`Импорт завершён: добавлено ${result.added}, заменено ${result.replaced}, удалено ${result.removed}.`);
    state.importFile = null;
    state.importPreview = null;
    await refresh();
    render();
}

async function exportAll() {
    // Use the same filter values as the visible Journal table.
    // Pass filters to the server so the export includes all matching records,
    // not just rows that may be rendered in the browser.
    const params = new URLSearchParams();
    if (state.periodId != null) params.set('periodId', String(state.periodId));
    if (state.journalGroupId) params.set('groupId', state.journalGroupId);
    if (state.journalSubjectId) params.set('subjectId', state.journalSubjectId);
    if (state.journalValue) params.set('value', state.journalValue);
    if (state.journalSearch.trim()) params.set('q', state.journalSearch.trim());

    const response = await fetch(`/api/export/grades.csv?${params.toString()}`, {
        credentials: 'same-origin'
    });
    if (response.status === 401) {
        window.location.replace('/index.html');
        throw new Error('Сессия закончилась.');
    }
    if (!response.ok) {
        throw new Error('Не удалось выгрузить оценки.');
    }

    const blob = await response.blob();
    const url = URL.createObjectURL(blob);
    const anchor = document.createElement('a');
    anchor.href = url;
    anchor.download = 'omni_grades.csv';
    document.body.appendChild(anchor);
    anchor.click();
    anchor.remove();
    setTimeout(() => URL.revokeObjectURL(url), 1500);
}

async function actions(action) {
    if (action === 'grade-add') return createOrEditGrade();
    if (action === 'export') return exportAll();
    if (action === 'import-preview') return importPreview();
    if (action === 'import-apply') return importApply();
    if (action === 'group-add') {
        return openModal('Добавить группу', '<div class="form-item"><label>Название группы</label><input class="field" name="name" required maxlength="80" placeholder="ИСП-24-1"></div>',
            async form => {
                const result = await api('/groups', { method: 'POST', body: JSON.stringify({ name: form.get('name') }) });
                state.groupId = result.id;
                notification('Группа создана.');
            });
    }
    if (action === 'student-add') {
        return openModal('Добавить студента', `<div class="form-item"><label>ФИО студента</label>
            <input class="field" name="fullName" required placeholder="Фамилия Имя Отчество"></div>
            <div class="form-item"><label>Группа</label><select name="groupId" class="field" required>
            ${selectOptions(state.groups, state.groupId)}</select></div>`,
        async form => {
            await api('/students', { method: 'POST', body: JSON.stringify({
                fullName: form.get('fullName'), groupId: Number(form.get('groupId'))
            }) });
            notification('Студент добавлен.');
        });
    }
}

async function initialize() {
    try {
        await api('/session');
        await refresh();
        render();
    } catch (error) {
        notification(error.message, true);
    }
}

$('.navigation').addEventListener('click', event => {
    const button = event.target.closest('[data-page]');
    if (!button) return;
    state.page = button.dataset.page;
    state.importPreview = null;
    render();
});

$('#global-period').addEventListener('change', async event => {
    state.periodId = Number(event.target.value);
    state.importPreview = null;
    await refreshGrades();
    render();
});

$('#logout').addEventListener('click', async () => {
    try { await api('/logout', { method: 'POST' }); }
    finally { window.location.replace('/index.html'); }
});

document.addEventListener('click', async event => {
    const actionButton = event.target.closest('[data-action]');
    const editButton = event.target.closest('[data-edit]');
    const studentButton = event.target.closest('[data-student]');
    const modalEdit = event.target.closest('[data-modal-edit]');
    try {
        if (actionButton) await actions(actionButton.dataset.action);
        if (editButton) await createOrEditGrade(Number(editButton.dataset.edit));
        if (studentButton) await showStudentGrades(Number(studentButton.dataset.student));
        if (modalEdit) {
            const gradeId = Number(modalEdit.dataset.modalEdit);
            $('#modal-root').innerHTML = '';
            await createOrEditGrade(gradeId);
        }
    } catch (error) {
        notification(error.message, true);
    }
});

initialize();

// Hours are synchronized on the server without an update button.
// Refresh the hours and change history while their page is open.
setInterval(async () => {
    if (state.page !== 'subjects') return;
    try {
        const [subjects, changes, curriculumStatus] = await Promise.all([
            api('/subjects'), api('/changes'), api('/curriculum/status')
        ]);
        Object.assign(state, { subjects, changes, curriculumStatus });
        render();
    } catch (error) {
        notification(error.message, true);
    }
}, 45_000);
