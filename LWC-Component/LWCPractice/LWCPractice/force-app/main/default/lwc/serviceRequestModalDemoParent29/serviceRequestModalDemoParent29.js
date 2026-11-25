import { LightningElement } from 'lwc';
import ServiceRequestDetailsModal
    from 'c/serviceRequestDetailsModalChild29';

import { ShowToastEvent }
    from 'lightning/platformShowToastEvent';
export default class ServiceRequestModalDemoParent29 extends LightningElement {
 async handleOpenModal(){
const result =
            await ServiceRequestDetailsModal.open({

                size: 'medium',

                description: 'Service Request Details',

                requestName: 'SR-1001',

                subject: 'Login Issue',

                priority: 'High',

                status: 'In Progress'

            });

        console.log('Modal result:', result);

        if (result === 'CLOSED') {

            this.showToast(
                'Success',
                'Modal closed successfully',
                'success'
            );
        }
    }

    showToast(title, message, variant) {

        this.dispatchEvent(
            new ShowToastEvent({
                title,
                message,
                variant
            })
        );
    
 }
}