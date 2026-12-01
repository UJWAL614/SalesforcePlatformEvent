import { LightningElement, wire } from 'lwc';
import getRequests from '@salesforce/apex/ServiceRequestDatatableDay26Controller.getServiceRequestList';
import { deleteRecord } from 'lightning/uiRecordApi';
import { refreshApex } from '@salesforce/apex';
import { NavigationMixin } from 'lightning/navigation';
import LightningConfirm from 'lightning/confirm';
import { ShowToastEvent } from 'lightning/platformShowToastEvent';

const PAGE_SIZE = 5;
const ROW_ACTIONS = [
    { label: 'View', name: 'view' },
    { label: 'Edit', name: 'edit' },
    { label: 'Delete', name: 'delete' }
];
const COLUMNS = [
    { label: 'Request Name', fieldName: 'Name', type: 'text', sortable: true },
    { label: 'Priority', fieldName: 'Priority__c', type: 'text', sortable: true },
    { label: 'Status', fieldName: 'Status__c', type: 'text', sortable: true },
    { label: 'Category', fieldName: 'Category__c', type: 'text', sortable: true },
    { type: 'action', typeAttributes: { rowActions: ROW_ACTIONS } }
];

export default class ServiceRequestDataTableDay27 extends NavigationMixin(LightningElement) {
    columns = COLUMNS;
    allRecords = [];
    visibleRecords = [];
    filteredRecords = [];
    selectedRecordIds = [];
    wiredResult;
    searchKey = '';
    sortedBy = '';
    sortDirection = 'asc';
    pageNumber = 1;
    pageSize = PAGE_SIZE;

    @wire(getRequests)
    wiredRequests(result) {
        this.wiredResult = result;
        if (result.data) {
            this.allRecords = result.data;
            this.applySortandSearch();
        } else if (result.error) {
            this.showToast('Error', 'Unable to load Service Requests.', 'error');
            console.error(result.error);
        }
    }

    handleSearch(event) {
        this.searchKey = event.target.value || '';
        this.pageNumber = 1;
        this.applySortandSearch();
    }

    applySortandSearch() {
        const search = this.searchKey.trim().toLowerCase();

        this.filteredRecords = this.allRecords.filter(record => {
            const name = (record.Name ?? '').toLowerCase();
            const subject = (record.Subject__c ?? '').toLowerCase();
            return name.includes(search) || subject.includes(search);
        });

        this.sortRecords();
        this.updateVisibleRecords();
    }

    handleSort(event) {
        this.sortedBy = event.detail.fieldName;
        this.sortDirection = event.detail.sortDirection;
        this.sortRecords();
        this.updateVisibleRecords();
    }

    sortRecords() {
        const sortBy = this.sortedBy;
        const direction = this.sortDirection === 'asc' ? 1 : -1;

        this.filteredRecords = [...this.filteredRecords].sort((a, b) => {
            const valueA = (a[sortBy] ?? '').toString().toLowerCase();
            const valueB = (b[sortBy] ?? '').toString().toLowerCase();
            return valueA.localeCompare(valueB, undefined, { numeric: true }) * direction;
        });
    }

    updateVisibleRecords() {
        const start = (this.pageNumber - 1) * this.pageSize;
        const end = start + this.pageSize;
        this.visibleRecords = this.filteredRecords.slice(start, end);
    }

    handlePrevious() {
        if (this.pageNumber > 1) {
            this.pageNumber--;
        }
        this.updateVisibleRecords();
    }

    handleNext() {
        if (this.pageNumber < this.totalPages) {
            this.pageNumber++;
        }
        this.updateVisibleRecords();
    }

    get totalPages() {
        return Math.max(1, Math.ceil(this.filteredRecords.length / this.pageSize));
    }

    get isPreviousDisabled() {
        return this.pageNumber <= 1;
    }

    get isNextDisabled() {
        return this.pageNumber >= this.totalPages;
    }

    // ROW ACTIONS (View / Edit / Delete menu)
    async handleRowAction(event) {
        const actionName = event.detail.action.name;
        const row = event.detail.row;

        if (actionName === 'view') {
            this.navigateToRecord(row.Id, 'view');
        } else if (actionName === 'edit') {
            this.navigateToRecord(row.Id, 'edit');
        } else if (actionName === 'delete') {
            await this.deleteSingleRecord(row.Id);
        }
    }

    navigateToRecord(recordId, actionName) {
        this[NavigationMixin.Navigate]({
            type: 'standard__recordPage',
            attributes: {
                recordId: recordId,
                objectApiName: 'Service_Request__c',
                actionName: actionName
            }
        });
    }

    async deleteSingleRecord(recordId) {
        const confirmed = await LightningConfirm.open({
            message: 'Are you sure you want to delete this Service Request?',
            label: 'Confirm Delete',
            theme: 'warning'
        });

        if (!confirmed) {
            return;
        }

        try {
            await deleteRecord(recordId);
            this.showToast('Success', 'Service Request deleted successfully.', 'success');
        } catch (error) {
            this.showToast('Error', this.getErrorMessage(error), 'error');
        }

        await this.refreshData();
    }

    async refreshData() {
        await refreshApex(this.wiredResult);

        if (this.pageNumber > this.totalPages) {
            this.pageNumber = this.totalPages;
        }
        this.updateVisibleRecords();
    }

    // ROW SELECTION (checkboxes)
    handleRowSelection(event) {
        this.selectedRecordIds = event.detail.selectedRows.map(record => record.Id);
    }

    get isDeleteDisabled() {
        return this.selectedRecordIds.length === 0;
    }

    async handleDeleteSelected() {
        const recordIds = [...this.selectedRecordIds];
        if (recordIds.length === 0) {
            return;
        }

        const confirmed = await LightningConfirm.open({
            message: `Are you sure you want to delete ${recordIds.length} selected records?`,
            label: 'Confirm Bulk Delete',
            theme: 'warning'
        });

        if (!confirmed) {
            return;
        }

        const results = await Promise.allSettled(
            recordIds.map(recordId => deleteRecord(recordId))
        );

        const successCount = results.filter(r => r.status === 'fulfilled').length;
        const failureCount = results.length - successCount;

        this.selectedRecordIds = [];
        await this.refreshData();

        if (failureCount === 0) {
            this.showToast('Success', `${successCount} records deleted successfully.`, 'success');
        } else {
            this.showToast('Partial Success', `${successCount} deleted, ${failureCount} failed.`, 'warning');
        }
    }

    // COMMON METHODS
    showToast(title, message, variant) {
        this.dispatchEvent(new ShowToastEvent({ title, message, variant }));
    }

    getErrorMessage(error) {
        return error?.body?.message || error?.message || 'Something went wrong.';
    }
}