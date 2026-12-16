(function () {
    'use strict';

    // Live validation progress. Enhances the Validate window page: instead of a plain POST that
    // blocks until the whole file is processed, the Run button opens a server-sent stream and the
    // seven processing steps (start checks -> checksums -> record count -> per-file progress ->
    // summary) are shown as they happen. The stream is a POST that carries the form's antiforgery
    // token (post-event-stream.js), never a GET. Without JS (or a browser that can read a streamed
    // body) the plain form still posts to the fallback action and renders the same summary
    // server-side.

    function init() {
        var root = document.querySelector('[data-module="validate-progress"]');
        if (!root) { return; }

        var streamUrl = root.getAttribute('data-stream-url');
        if (!streamUrl || !window.postEventStream || !window.postEventStream.supported()) { return; }

        var form = root.querySelector('[data-validate-form]');
        var startButton = root.querySelector('[data-validate-start]');
        var statusWrapper = root.querySelector('[data-validate-status-wrapper]');
        var statusLine = root.querySelector('[data-validate-status]');
        var summary = root.querySelector('[data-validate-summary]');
        var detail = root.querySelector('[data-validate-detail]');
        var done = root.querySelector('[data-validate-done]');

        var fields = {
            recordsRead: root.querySelector('[data-validate-records-read]'),
            recordsProcessed: root.querySelector('[data-validate-records-processed]'),
            filesWritten: root.querySelector('[data-validate-files-written]'),
            errorCount: root.querySelector('[data-validate-errors]')
        };

        if (!startButton || !form) { return; }

        startButton.addEventListener('click', function (e) {
            e.preventDefault();
            begin();
        });

        function begin() {
            // Step 1: show that checks are starting and disable the other actions on the page so the
            // run can't be triggered twice or navigated away from mid-process.
            disableOtherButtons();
            if (form) { form.classList.add('govuk-!-display-none'); }
            if (statusWrapper) { statusWrapper.classList.remove('govuk-!-display-none'); }
            setStatus('Starting checks…');

            var finished = false;

            window.postEventStream(streamUrl, form, function (type, data) {
                if (type !== 'progress') { return; }

                render(data);

                if (data.isComplete) {
                    finished = true;
                    showSummary(data);
                }
            }, function () {
                // Only surface a message if we never finished.
                if (finished) { return; }
                setStatus('Connection lost. Refresh the page to try again.');
                showDone();
            });
        }

        function render(data) {
            setText(fields.recordsRead, data.recordsRead);
            setText(fields.recordsProcessed, data.recordsProcessed);
            setText(fields.filesWritten, data.filesWritten);
            setText(fields.errorCount, data.errorCount);
            setStatus(data.message);
        }

        function showSummary(data) {
            if (!summary) { return; }

            var title = data.isError ? 'Validation failed' : 'Validation complete';
            var panel = document.createElement('div');
            panel.className = 'govuk-panel govuk-panel--confirmation';
            if (data.isError) {
                panel.style.background = '#d4351c';
            }

            var heading = document.createElement('h2');
            heading.className = 'govuk-panel__title';
            heading.textContent = title;

            var body = document.createElement('div');
            body.className = 'govuk-panel__body';
            body.textContent = data.message;

            panel.appendChild(heading);
            panel.appendChild(body);

            summary.innerHTML = '';
            summary.appendChild(panel);

            if (data.schoolSummary && data.schoolSummary.length) {
                var note = buildSampleNote(data.schoolSummary);
                if (note) { summary.appendChild(note); }
            }

            summary.classList.remove('govuk-!-display-none');
            showDetail(data);
            showDone();
        }

        // Outside the live region, so a screen reader does not read whole tables aloud.
        function showDetail(data) {
            if (!detail) { return; }

            detail.textContent = '';
            if (data.rowErrors && data.rowErrors.length) {
                if (data.errorCount > data.rowErrors.length) {
                    detail.appendChild(paragraph('Showing the first ' + data.rowErrors.length + ' of ' + data.errorCount +
                        ' errors. Correct these, then validate again to see the rest.'));
                }
                detail.appendChild(paragraph('Row 1 is the header row of the CSV file.'));
                detail.appendChild(buildRowErrorsTable(data.rowErrors));
            }
            if (data.schoolSummary && data.schoolSummary.length) {
                detail.appendChild(buildSummaryTable(data.schoolSummary));
            }
            detail.classList.remove('govuk-!-display-none');
        }

        function paragraph(text) {
            var p = document.createElement('p');
            p.className = 'govuk-body';
            p.textContent = text;
            return p;
        }

        function buildRowErrorsTable(rowErrors) {
            var headings = ['LAESTAB', 'Data file', 'Row', 'Field', 'Problem'];
            var pane = document.createElement('div');
            pane.className = 'moj-scrollable-pane';
            pane.setAttribute('role', 'region');
            pane.setAttribute('tabindex', '0');
            pane.setAttribute('aria-label', 'Validation errors');

            var table = document.createElement('table');
            table.className = 'govuk-table';

            var caption = document.createElement('caption');
            caption.className = 'govuk-table__caption govuk-table__caption--m';
            caption.textContent = 'Validation errors';
            table.appendChild(caption);

            var thead = document.createElement('thead');
            thead.className = 'govuk-table__head';
            var headingRow = row('th', headings.map(function (heading) {
                return { text: heading, className: 'govuk-table__header' };
            }));
            for (var h = 0; h < headingRow.children.length; h++) {
                headingRow.children[h].setAttribute('scope', 'col');
            }
            thead.appendChild(headingRow);
            table.appendChild(thead);

            var tbody = document.createElement('tbody');
            tbody.className = 'govuk-table__body';
            for (var i = 0; i < rowErrors.length; i++) {
                var error = rowErrors[i];
                var rowNumber = typeof error.row === 'number' ? error.row : 'Sample data';
                var cells = [error.laestab, error.dataFile, rowNumber, error.field, error.problem];
                tbody.appendChild(row('td', cells.map(function (text) {
                    return { text: text, className: 'govuk-table__cell' };
                })));
            }
            table.appendChild(tbody);
            pane.appendChild(table);
            return pane;
        }

        // The link back to the window. Shown only when the run has stopped, so an admin does not
        // leave mid-run.
        function showDone() {
            if (done) { done.classList.remove('govuk-!-display-none'); }
        }

        // #936: says how many schools use sample data, as the no-JS summary does. Null when none do.
        function buildSampleNote(schoolSummary) {
            var count = 0;
            for (var i = 0; i < schoolSummary.length; i++) {
                if (schoolSummary[i].usesSampleData) { count++; }
            }
            if (count === 0) { return null; }

            var note = document.createElement('div');
            note.className = 'govuk-inset-text';
            note.setAttribute('data-validate-sample-note', '');
            note.textContent = (count === 1 ? '1 school uses' : count + ' schools use') +
                ' sample data. The table marks ' + (count === 1 ? 'it' : 'them') +
                '. Their records are generated, not from the supplier file.';
            return note;
        }

        // #936: the LAESTAB cell, with a "Sample data" tag when the school uses sample data.
        function laestabCell(school) {
            var cell = document.createElement('td');
            cell.className = 'govuk-table__cell';
            cell.appendChild(document.createTextNode(school.laestab));
            if (school.usesSampleData) {
                var tag = document.createElement('strong');
                tag.className = 'govuk-tag govuk-tag--yellow govuk-!-margin-left-2';
                tag.textContent = 'Sample data';
                cell.appendChild(tag);
            }
            return cell;
        }

        // Records-processed-per-LAESTAB table with a totals footer, mirroring the server-rendered
        // no-JS summary.
        function buildSummaryTable(schoolSummary) {
            var table = document.createElement('table');
            table.className = 'govuk-table';

            var caption = document.createElement('caption');
            caption.className = 'govuk-table__caption govuk-table__caption--m';
            caption.textContent = 'Records processed per LAESTAB';
            table.appendChild(caption);

            var thead = document.createElement('thead');
            thead.className = 'govuk-table__head';
            thead.appendChild(row('th', [
                { text: 'LAESTAB', className: 'govuk-table__header' },
                { text: 'Records processed', className: 'govuk-table__header govuk-table__header--numeric' }
            ]));
            table.appendChild(thead);

            var tbody = document.createElement('tbody');
            tbody.className = 'govuk-table__body';
            var total = 0;
            for (var i = 0; i < schoolSummary.length; i++) {
                var school = schoolSummary[i];
                total += school.recordCount;
                var tr = row('td', [
                    { text: school.recordCount, className: 'govuk-table__cell govuk-table__cell--numeric' }
                ]);
                tr.insertBefore(laestabCell(school), tr.firstChild);
                tbody.appendChild(tr);
            }
            table.appendChild(tbody);

            var tfoot = document.createElement('tfoot');
            tfoot.className = 'govuk-table__foot';
            tfoot.appendChild(row('td', [
                { text: 'Total LAESTAB: ' + schoolSummary.length, className: 'govuk-table__header' },
                { text: total, className: 'govuk-table__cell govuk-table__cell--numeric' }
            ]));
            table.appendChild(tfoot);

            return table;
        }

        function row(cellTag, cells) {
            var tr = document.createElement('tr');
            tr.className = 'govuk-table__row';
            for (var i = 0; i < cells.length; i++) {
                var cell = document.createElement(cellTag);
                cell.className = cells[i].className;
                cell.textContent = cells[i].text;
                tr.appendChild(cell);
            }
            return tr;
        }

        function disableOtherButtons() {
            var buttons = document.querySelectorAll('.govuk-button, button');
            for (var i = 0; i < buttons.length; i++) {
                var button = buttons[i];
                button.setAttribute('disabled', 'disabled');
                button.setAttribute('aria-disabled', 'true');
                button.classList.add('govuk-button--disabled');
            }
        }

        function setStatus(message) {
            if (statusLine && typeof message === 'string') { statusLine.textContent = message; }
        }

        function setText(el, value) {
            if (el && value !== undefined && value !== null) { el.textContent = value; }
        }
    }

    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }
})();
