import { LightningElement } from 'lwc';
import { deleteRecord } from 'lightning/uiRecordApi';
import { ShowToastEvent } from 'lightning/platformShowToastEvent';

export default class ReusableConfirmDialog28 extends LightningElement {
    recordId ='';
    showConfirmation = false;
    handleRecordIdChange(event){
        this.recordId = event.target.value;
    }

    handleDeleteClick(event){
         if (!this.recordId) {
            this.showToastMsg(
                'Error',
                'Please enter a record ID.',
                'error'
            );
            return;
        }
        this.showConfirmation = true;
        }

    handleCancel() {
        this.showConfirmation = false;
        this.showToastMsg(
            'Cancelled',
            'Delete operation cancelled.',
            'info'
        );
    }

    async handleConfirm(){
         this.showConfirmation = false;
         try{
             await deleteRecord(this.recordId);
               this.showToastMsg(
                'Success',
                'Service Request deleted successfully.',
                'success'
            );

            this.recordId = '';
         }
         catch(error){
            this.dispatchEvent(new ShowToastEvent({
                title: 'Error',
                message:  error.body?.message || error.message,
                variant:error
            }))
         }
    }


    showToastMsg(title, message, event)
    {
        this.dispatchEvent(
            new ShowToastEvent({
                title: title,
                message: message,
                variant: variant
            })
        )

    }
     
}